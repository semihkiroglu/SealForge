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
            warnings.Add(new HealthWarning
            {
                Code = "TOKEN_STATUS_UNAVAILABLE",
                Message = "Token health provider is unavailable.",
                Severity = HealthWarningSeverity.Warning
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
                    Message = "One or more clients have no IP allowlist configured. Consider restricting their access by source IP.",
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
            // or signing-tool readiness; still check soft-locked keys.
        }
        else
        {
            // ── Signing-tool readiness ─────────────────────────
            if (!snapshot.JsignAvailable)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "JSIGN_UNAVAILABLE",
                    Message = "Jsign signing tool (jsign) is not found or not executable on the worker. Artifact signing is unavailable.",
                    Severity = HealthWarningSeverity.Critical
                });
            }

            if (!snapshot.VerificationAvailable)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "VERIFICATION_UNAVAILABLE",
                    Message = "Verification tool is unavailable on the worker (neither osslsigncode nor dotnet verification is usable). Post-sign verification cannot be performed.",
                    Severity = HealthWarningSeverity.Critical
                });
            }

            // A registered token makes TSA configuration mandatory. Without a
            // token, the TOKEN_NOT_CONFIGURED warning already explains the
            // blocked signing path, so a second timestamp warning is noise.
            if (snapshot.TokenRegistered && !snapshot.TimestampReachable)
            {
                var timestampConfigured = !string.IsNullOrWhiteSpace(snapshot.TimestampUrl);
                warnings.Add(new HealthWarning
                {
                    Code = timestampConfigured ? "TIMESTAMP_UNAVAILABLE" : "TIMESTAMP_NOT_CONFIGURED",
                    Message = timestampConfigured
                        ? "Timestamp authority (TSA) server is unreachable or returned errors. Signed artifacts cannot be timestamped until it responds."
                        : "Timestamp authority (TSA) is not configured. Configure signing.timestamp_url under Admin → Settings → Signing; signing remains blocked without mandatory timestamping.",
                    Severity = HealthWarningSeverity.Critical
                });
            }

            if (!snapshot.TokenRegistered)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "TOKEN_NOT_REGISTERED",
                    Message = "No physical signing token is registered. Signing is unavailable until a token is enrolled in Admin → Tokens.",
                    Severity = HealthWarningSeverity.Critical
                });
            }

            // ── PIN secret provider checks ──────────────────────
            // PIN state belongs to the physical registration, never a selected certificate.
            var tokenConfigured = snapshot.TokenRegistered;
            var pinRequiresReentry = snapshot.PinZeroized ||
                string.Equals(snapshot.SigningReadiness?.ReasonCode, "PIN_REQUIRED_REENTRY", StringComparison.Ordinal) ||
                !string.IsNullOrWhiteSpace(snapshot.PinLifecycleReason) &&
                snapshot.PinLifecycleReason.Contains("re-entry", StringComparison.OrdinalIgnoreCase);
            if (tokenConfigured && (pinRequiresReentry ||
                (string.Equals(snapshot.PinStorageMode, "encrypted-blob", StringComparison.OrdinalIgnoreCase) &&
                 !snapshot.EncryptedPinBlobPresent)))
            {
                warnings.Add(new HealthWarning
                {
                    Code = "PIN_REQUIRED_REENTRY",
                    Message = snapshot.PinLifecycleReason ??
                        "PIN required — re-enter it in the token review panel. The worker has no usable encrypted PIN material.",
                    Severity = HealthWarningSeverity.Critical
                });
            }
            else if (tokenConfigured && (!snapshot.PinSecretFileConfigured || !snapshot.PinSecretFileExists
                || !snapshot.PinSecretFileReadable || !snapshot.PinSecretFileHasContent))
            {
                warnings.Add(new HealthWarning
                {
                    Code = "PIN_SECRET_MISSING",
                    Message = "PIN secret provider is not configured or the secret file is inaccessible. Signing operations that require PIN will fail.",
                    Severity = HealthWarningSeverity.Critical
                });
            }
            else if (tokenConfigured && snapshot.PinSecretFileExists && snapshot.PinSecretFileReadable
                     && !snapshot.PinSecretFileOwnerOnly)
            {
                // PIN file exists and is readable, but permissions are too broad
                warnings.Add(new HealthWarning
                {
                    Code = "PIN_PERMISSIONS_TOO_BROAD",
                    Message = "PIN secret file permissions are too broad — tighten them to owner-only. The file must be readable only by the worker process owner.",
                    Severity = HealthWarningSeverity.Warning
                });
            }

            if (snapshot.Pkcs11Module is not null)
                AddStructuredTokenStatusWarnings(warnings, snapshot, tokenId);
            else
                warnings.Add(new HealthWarning
                {
                    Code = "TOKEN_STATUS_UNAVAILABLE",
                    Message = "Signing worker component metadata is unavailable.",
                    Severity = HealthWarningSeverity.Warning
                });

            // ── Host swap detection ─────────────────────────────
            // Advisory only — does not block signing. Container swap is
            // prevented via compose memswap_limit; this warns when the
            // deployment host itself has active swap.
            if (snapshot.SwapActive)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "SWAP_DETECTED",
                    Message = "Active swap detected on the deployment host. Container swap is restricted via cgroup memory limits, but host swap may still page out process memory (including PIN plaintext) to disk under memory pressure.",
                    Severity = HealthWarningSeverity.Warning
                });
            }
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
    }

    private static void AddTokenNotConfiguredWarning(
        List<HealthWarning> warnings,
        string? reason,
        string tokenId = "")
    {
        var message = reason
            ?? "A physical signing token has not been registered.";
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
