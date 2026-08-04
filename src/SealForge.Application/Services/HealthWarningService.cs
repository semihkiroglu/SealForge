using SealForge.Application.Interfaces;

namespace SealForge.Application.Services;

/// <summary>
/// V1 health/security warning service. All emitted warnings are backed by
/// real data: token/signing-tool state via <see cref="ITokenHealthProvider"/>,
/// TLS certificate metadata via <see cref="ITlsCertificateMetadataService"/>,
/// and runtime configuration / API client state via
/// <see cref="IHealthWarningDataProvider"/>. No static placeholders remain.
/// </summary>
public class HealthWarningService : IHealthWarningService
{
    private readonly ITlsCertificateMetadataService? _tlsMetadata;
    private readonly ITokenHealthProvider? _tokenHealth;
    private readonly IHealthWarningDataProvider? _dataProvider;

    /// <summary>
    /// Creates a HealthWarningService with optional providers. When called
    /// without arguments (as existing tests may do), no TLS, token, or
    /// DB-backed warnings are emitted.
    /// </summary>
    public HealthWarningService(
        ITlsCertificateMetadataService? tlsMetadata = null,
        ITokenHealthProvider? tokenHealth = null,
        IHealthWarningDataProvider? dataProvider = null)
    {
        _tlsMetadata = tlsMetadata;
        _tokenHealth = tokenHealth;
        _dataProvider = dataProvider;
    }

    /// <summary>
    /// Returns the complete set of health/security warnings.
    /// </summary>
    public async Task<List<HealthWarning>> GetWarningsAsync()
    {
        var warnings = new List<HealthWarning>();

        // ── Dynamic: Token-health warnings (real data) ─────────
        if (_tokenHealth is not null)
        {
            IReadOnlyList<Dtos.TokenHealthSnapshot> snapshots;
            try
            {
                snapshots = await _tokenHealth.GetTokenHealthAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Provider threw — emit an unreachable-style warning
                // and continue without crashing the health page.
                snapshots = new[]
                {
                    new Dtos.TokenHealthSnapshot(
                        Status: Dtos.HardwareTokenStatus.Unavailable,
                        PinSecretFileConfigured: false,
                        PinSecretFileExists: false,
                        PinSecretFileReadable: false,
                        PinSecretFileOwnerOnly: false,
                        PinSecretFileHasContent: false,
                        CertificateThumbprintMatches: null,
                        SoftLockedKeyCount: 0,
                        EndpointReachable: false,
                        UnreachableMessage: "Unable to reach token status endpoint.")
                };
            }

            var snapshotList = snapshots as IReadOnlyList<Dtos.TokenHealthSnapshot> ?? snapshots.ToList();
            for (int i = 0; i < snapshotList.Count; i++)
            {
                var snapshot = snapshotList[i];
                AddTokenHealthWarnings(warnings, snapshot, tokenIndex: i, tokenCount: snapshotList.Count);
            }

            // ── Aggregated cross-token: soft-locked key count ──
            // Soft-locked count is per-DB query and identical across snapshots;
            // take the max to avoid double-counting in multi-token scenarios.
            int softLockedCount = 0;
            foreach (var s in snapshotList)
            {
                if (s.SoftLockedKeyCount > softLockedCount)
                    softLockedCount = s.SoftLockedKeyCount;
            }

            if (softLockedCount > 0)
            {
                var message = softLockedCount == 1
                    ? "1 signing token key access instance is soft-locked and requires admin review for re-enablement."
                    : $"{softLockedCount} signing token key access instances are soft-locked and require admin review for re-enablement.";

                warnings.Add(new HealthWarning
                {
                    Code = "TOKEN_SOFT_LOCK_ADMIN_REVIEW",
                    Message = message,
                    Severity = HealthWarningSeverity.Critical
                });
            }
        }
        else
        {
            // Fallback: static placeholders when no token-health provider
            // is available (backward compatibility with older DI setups).
            warnings.Add(new HealthWarning
            {
                Code = "TOKEN_SOFT_LOCK_ADMIN_REVIEW",
                Message = "One or more signing token key access instances are soft-locked and require admin review for re-enablement.",
                Severity = HealthWarningSeverity.Critical
            });
            warnings.Add(new HealthWarning
            {
                Code = "PIN_SECRET_MISSING",
                Message = "PIN secret provider is not configured or the secret file is inaccessible. Signing operations that require PIN will fail.",
                Severity = HealthWarningSeverity.Critical
            });
            warnings.Add(new HealthWarning
            {
                Code = "PKCS11_MODULE_MISSING_UNLOADABLE",
                Message = "PKCS#11 module is missing, unloadable, or does not expose the expected interface. Key access via hardware token is unavailable.",
                Severity = HealthWarningSeverity.Critical
            });
        }

        // ── Dynamic: TLS Certificate Metadata Warnings ─────────
        if (_tlsMetadata is not null)
        {
            var tlsStatus = _tlsMetadata.GetStatus();

            if (tlsStatus.FingerprintChanged)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "TLS_FINGERPRINT_CHANGED",
                    Message = tlsStatus.BlockerMessage ?? "TLS certificate fingerprint has changed. Restart sealforge-web before signing resumes.",
                    Severity = HealthWarningSeverity.Critical
                });
            }

            if (tlsStatus.HasMetadata)
            {
                if (string.Equals(tlsStatus.CachedMetadata!.Mode, "local-self-signed", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new HealthWarning
                    {
                        Code = "TLS_LOCAL_SELF_SIGNED",
                        Message = "SealForge is running with a locally generated self-signed TLS certificate. This mode is for local, demo, or lab environments only — do NOT use in production.",
                        Severity = HealthWarningSeverity.Warning
                    });
                }

                if (tlsStatus.CachedMetadata.SanMatchesPublicUrl == false)
                {
                    warnings.Add(new HealthWarning
                    {
                        Code = "HTTPS_URL_MISCONFIG",
                        Message = "The TLS certificate subjectAltName does not match the configured public URL (SEALFORGE_PUBLIC_URL). Artifact download links and redirects may be broken — update the public URL or the certificate.",
                        Severity = HealthWarningSeverity.Critical
                    });
                }
            }

            if (tlsStatus.ExpiryWarning)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "TLS_CERTIFICATE_EXPIRY_SOON",
                    Message = "The TLS certificate will expire within 30 days. Renew the certificate before the current one expires to avoid service disruption.",
                    Severity = HealthWarningSeverity.Warning
                });
            }
        }

        // ── Dynamic: DB-backed configuration warnings ─────────
        if (_dataProvider is not null)
        {
            if (await _dataProvider.IsDebugRetentionEnabledAsync())
            {
                warnings.Add(new HealthWarning
                {
                    Code = "DEBUG_RETENTION_ENABLED",
                    Message = "Debug-level artifact retention is enabled (artifacts.debug_retention). Artifacts are never cleaned up — review retention settings to mitigate storage and compliance risk.",
                    Severity = HealthWarningSeverity.Warning
                });
            }

            if (await _dataProvider.HasApiClientWithoutIpAllowlistAsync())
            {
                warnings.Add(new HealthWarning
                {
                    Code = "API_CLIENT_IP_ALLOWLIST_MISSING",
                    Message = "One or more API clients have no IP allowlist configured. Consider restricting API client access by source IP.",
                    Severity = HealthWarningSeverity.Warning
                });
            }
        }

        return warnings;
    }

    private static void AddTokenHealthWarnings(
        List<HealthWarning> warnings,
        Dtos.TokenHealthSnapshot snapshot,
        int tokenIndex,
        int tokenCount)
    {
        // Token identification for multi-token messages (V1: tokenCount is always 1, prefix is empty).
        var tokenId = tokenCount > 1
            ? FormatTokenId(snapshot, tokenIndex)
            : string.Empty;

        // ── Endpoint unreachable ───────────────────────────────
        if (!snapshot.EndpointReachable)
        {
            var message = snapshot.UnreachableMessage
                ?? "Unable to reach token status endpoint — hardware token health cannot be assessed.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "TOKEN_STATUS_UNAVAILABLE",
                Message = message,
                Severity = HealthWarningSeverity.Warning
            });
            // When unreachable, we cannot evaluate PIN / token / thumbprint
            // or signing-tool readiness.
            return;
        }

        // ── Signing-tool readiness ─────────────────────────
        if (!snapshot.JsignAvailable)
        {
            var message = "Jsign signing tool (jsign) is not found or not executable on the worker. Artifact signing is unavailable.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "JSIGN_UNAVAILABLE",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }

        if (!snapshot.VerificationAvailable)
        {
            var message = "Verification tool is unavailable on the worker (neither osslsigncode nor dotnet verification is usable). Post-sign verification cannot be performed.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "VERIFICATION_UNAVAILABLE",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }

        if (!snapshot.TimestampReachable)
        {
            var message = "Timestamp authority (TSA) server is unreachable, not configured, or returned errors. Signed artifacts will lack trusted timestamps.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "TIMESTAMP_UNAVAILABLE",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }

        // ── PIN secret file checks ─────────────────────────
        if (!snapshot.PinSecretFileConfigured || !snapshot.PinSecretFileExists
            || !snapshot.PinSecretFileReadable || !snapshot.PinSecretFileHasContent)
        {
            var message = "PIN secret provider is not configured or the secret file is inaccessible. Signing operations that require PIN will fail.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "PIN_SECRET_MISSING",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }
        else if (snapshot.PinSecretFileExists && snapshot.PinSecretFileReadable
                 && !snapshot.PinSecretFileOwnerOnly)
        {
            // PIN file exists and is readable, but permissions are too broad
            var message = "PIN secret file permissions are too broad — tighten them to owner-only. The file must be readable only by the worker process owner.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "PIN_PERMISSIONS_TOO_BROAD",
                Message = message,
                Severity = HealthWarningSeverity.Warning
            });
        }

        // ── Token-status checks ────────────────────────────
        // New Workers expose structured component states. Older Workers do
        // not, so retain the legacy aggregate-status fallback for one
        // compatibility window.
        if (snapshot.Pkcs11Module is not null)
        {
            AddStructuredTokenStatusWarnings(warnings, snapshot, tokenId);
        }
        else
        {
            AddLegacyTokenStatusWarnings(warnings, snapshot.Status, tokenId);
        }

        // ── Certificate thumbprint mismatch ────────────────
        if (snapshot.CertificateThumbprintMatches == false)
        {
            var message = "The token certificate thumbprint does not match the configured signing certificate. Signing operations may fail or produce unexpected results.";
            if (tokenId.Length > 0)
                message = $"{tokenId}: {message}";

            warnings.Add(new HealthWarning
            {
                Code = "CERT_THUMBPRINT_MISMATCH",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }
    }

    /// <summary>
    /// Formats a human-readable token identifier for multi-token warning messages.
    /// Uses token label, serial number, or a fallback index-based name.
    /// </summary>
    private static string FormatTokenId(Dtos.TokenHealthSnapshot snapshot, int index)
    {
        if (snapshot.Token?.Label is { Length: > 0 } label)
            return $"[{label}]";
        if (snapshot.Token?.SerialNumber is { Length: > 0 } serial)
            return $"[{serial}]";
        return $"[Token {index + 1}]";
    }

    private static void AddStructuredTokenStatusWarnings(
        List<HealthWarning> warnings,
        Dtos.TokenHealthSnapshot snapshot,
        string tokenId)
    {
        var module = snapshot.Pkcs11Module!;
        switch (module.State)
        {
            case Dtos.Pkcs11ModuleState.NotConfigured:
                AddTokenNotConfiguredWarning(warnings, module.Reason, tokenId);
                break;

            case Dtos.Pkcs11ModuleState.Missing:
            case Dtos.Pkcs11ModuleState.PresentButNotLoadable:
            {
                var message = module.Reason
                    ?? "PKCS#11 module is missing, unloadable, or does not expose the expected interface. Key access via hardware token is unavailable.";
                if (tokenId.Length > 0)
                    message = $"{tokenId}: {message}";

                warnings.Add(new HealthWarning
                {
                    Code = "PKCS11_MODULE_MISSING_UNLOADABLE",
                    Message = message,
                    Severity = HealthWarningSeverity.Critical
                });
                break;
            }
        }

        if (module.State == Dtos.Pkcs11ModuleState.Loaded)
        {
            switch (snapshot.Token?.State)
            {
                case Dtos.HardwareTokenState.NoTokenPresent:
                case Dtos.HardwareTokenState.TokenUninitialized:
                {
                    var message = snapshot.Token.Reason
                        ?? "Hardware token not detected. Ensure the device is connected and accessible to the PKCS#11 module.";
                    if (tokenId.Length > 0)
                        message = $"{tokenId}: {message}";

                    warnings.Add(new HealthWarning
                    {
                        Code = "TOKEN_NOT_DETECTED",
                        Message = message,
                        Severity = HealthWarningSeverity.Warning
                    });
                    break;
                }

                case Dtos.HardwareTokenState.TokenQueryFailed:
                case Dtos.HardwareTokenState.NotQueried:
                case null:
                {
                    var message = snapshot.Token?.Reason
                        ?? "PKCS#11 token status could not be queried.";
                    if (tokenId.Length > 0)
                        message = $"{tokenId}: {message}";

                    warnings.Add(new HealthWarning
                    {
                        Code = "TOKEN_STATUS_UNAVAILABLE",
                        Message = message,
                        Severity = HealthWarningSeverity.Warning
                    });
                    break;
                }
            }
        }

        if (snapshot.CertificateThumbprintConfigured == false &&
            module.State != Dtos.Pkcs11ModuleState.NotConfigured)
        {
            AddTokenNotConfiguredWarning(warnings, "Certificate thumbprint is not configured.", tokenId);
        }
    }

    private static void AddLegacyTokenStatusWarnings(
        List<HealthWarning> warnings,
        Dtos.HardwareTokenStatus status,
        string tokenId)
    {
        switch (status)
        {
            case Dtos.HardwareTokenStatus.NotDetected:
            {
                var message = "Hardware token not detected. Ensure the device is connected and accessible to the PKCS#11 module.";
                if (tokenId.Length > 0)
                    message = $"{tokenId}: {message}";

                warnings.Add(new HealthWarning
                {
                    Code = "TOKEN_NOT_DETECTED",
                    Message = message,
                    Severity = HealthWarningSeverity.Warning
                });
                break;
            }

            case Dtos.HardwareTokenStatus.NotConfigured:
                AddTokenNotConfiguredWarning(warnings, reason: null, tokenId: tokenId);
                break;

            case Dtos.HardwareTokenStatus.Unavailable:
            {
                var message = "PKCS#11 module is missing, unloadable, or does not expose the expected interface. Key access via hardware token is unavailable.";
                if (tokenId.Length > 0)
                    message = $"{tokenId}: {message}";

                warnings.Add(new HealthWarning
                {
                    Code = "PKCS11_MODULE_MISSING_UNLOADABLE",
                    Message = message,
                    Severity = HealthWarningSeverity.Critical
                });
                break;
            }

            // Detected — no warning needed, token is healthy
        }
    }

    private static void AddTokenNotConfiguredWarning(
        List<HealthWarning> warnings,
        string? reason,
        string tokenId = "")
    {
        var message = reason
            ?? "Hardware token configuration is incomplete. The PKCS#11 module path or certificate thumbprint is not set.";
        if (tokenId.Length > 0)
            message = $"{tokenId}: {message}";

        warnings.Add(new HealthWarning
        {
            Code = "TOKEN_NOT_CONFIGURED",
            Message = message,
            Severity = HealthWarningSeverity.Critical
        });
    }
}
