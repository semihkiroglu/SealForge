using SealForge.Application.Interfaces;

namespace SealForge.Application.Services;

/// <summary>
/// V1 health/security warning service. Returns a code-defined set of checks
/// over the current DB/config state. Token-related warnings are now backed
/// by real data via <see cref="ITokenHealthProvider"/>; other warnings
/// remain static placeholders for V1.
/// Includes TLS certificate metadata warnings from the injected
/// <see cref="ITlsCertificateMetadataService"/>.
/// </summary>
public class HealthWarningService : IHealthWarningService
{
    private readonly ITlsCertificateMetadataService? _tlsMetadata;
    private readonly ITokenHealthProvider? _tokenHealth;

    /// <summary>
    /// Creates a HealthWarningService with optional TLS metadata and token-health providers.
    /// When called without arguments (as existing tests may do), no TLS or token
    /// warnings are emitted — only the static placeholder set.
    /// </summary>
    public HealthWarningService(
        ITlsCertificateMetadataService? tlsMetadata = null,
        ITokenHealthProvider? tokenHealth = null)
    {
        _tlsMetadata = tlsMetadata;
        _tokenHealth = tokenHealth;
    }

    /// <summary>
    /// Returns the complete set of health/security warnings.
    /// </summary>
    public async Task<List<HealthWarning>> GetWarningsAsync()
    {
        var warnings = new List<HealthWarning>
        {
            // ── Static Critical ────────────────────────────────
            new()
            {
                Code = "SETUP_INCOMPLETE",
                Message = "Initial setup has not been completed. No admin user exists and the system is not operational. Complete the setup flow via the web UI using the setup code from the Docker logs.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "JSIGN_UNAVAILABLE",
                Message = "Jsign signing tool (jsign) is not found on PATH or is not executable. Artifact signing is unavailable.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "TIMESTAMP_UNAVAILABLE",
                Message = "Timestamp authority (TSA) server is unreachable, not configured, or returned errors. Signed artifacts will lack trusted timestamps.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "VERIFICATION_UNAVAILABLE",
                Message = "Verification tool is unavailable or misconfigured. Post-sign verification cannot be performed.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "HTTPS_URL_MISCONFIG",
                Message = "Service is not configured with a valid HTTPS public URL. Artifact download links and redirects may be insecure or broken.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "ADMIN_MFA_SETUP_MISSING",
                Message = "No admin user has MFA enrolled. Admin setup or MFA enrollment is required before administrative operations can be authenticated.",
                Severity = HealthWarningSeverity.Critical
            },
            // ── Static Warning ──────────────────────────────────
            new()
            {
                Code = "NOOP_SCANNER_ACTIVE",
                Message = "NoOpScanner is active — uploaded artifacts are not being scanned for malware. Configure a real antivirus scanner for production use.",
                Severity = HealthWarningSeverity.Warning
            },
            new()
            {
                Code = "DEBUG_RETENTION_ENABLED",
                Message = "Debug-level artifact retention is enabled. Artifacts may be retained longer than necessary, increasing storage and compliance risk.",
                Severity = HealthWarningSeverity.Warning
            },
            new()
            {
                Code = "WORKER_PRIVILEGED",
                Message = "Worker process is running with elevated privileges (e.g., root). Production workers should run with minimal required permissions.",
                Severity = HealthWarningSeverity.Warning
            },
            new()
            {
                Code = "API_CLIENT_IP_ALLOWLIST_MISSING",
                Message = "One or more API clients have no IP allowlist configured. Consider restricting API client access by source IP.",
                Severity = HealthWarningSeverity.Warning
            },
            new()
            {
                Code = "OUTPUT_RETENTION_LONG",
                Message = "Artifact output retention period is longer than the recommended maximum (default). Review retention settings to mitigate storage and compliance risk.",
                Severity = HealthWarningSeverity.Warning
            },
            new()
            {
                Code = "BREAK_GLASS_ADMIN_ENABLED",
                Message = "Break-glass local admin account is enabled. This account should only be enabled for emergency access and its use should be monitored.",
                Severity = HealthWarningSeverity.Warning
            },
            // ── Static Info ─────────────────────────────────────
            new()
            {
                Code = "SERVICE_RUNNING",
                Message = "SealForge V1 service is running and accepting requests.",
                Severity = HealthWarningSeverity.Info
            },
        };

        // ── Dynamic: Token-health warnings (real data) ─────────
        if (_tokenHealth is not null)
        {
            try
            {
                var snapshot = await _tokenHealth.GetTokenHealthAsync();
                AddTokenHealthWarnings(warnings, snapshot);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Provider threw — emit an unreachable-style warning
                // and continue without crashing the health page.
                AddTokenHealthWarnings(warnings, new Dtos.TokenHealthSnapshot(
                    Status: Dtos.HardwareTokenStatus.Unavailable,
                    PinSecretFileConfigured: false,
                    PinSecretFileExists: false,
                    PinSecretFileReadable: false,
                    PinSecretFileOwnerOnly: false,
                    PinSecretFileHasContent: false,
                    CertificateThumbprintMatches: null,
                    SoftLockedKeyCount: 0,
                    EndpointReachable: false,
                    UnreachableMessage: "Unable to reach token status endpoint."));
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

        // ── TLS Certificate Metadata Warnings ─────────────────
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

            if (tlsStatus.HasMetadata && string.Equals(tlsStatus.CachedMetadata!.Mode, "local-self-signed", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(new HealthWarning
                {
                    Code = "TLS_LOCAL_SELF_SIGNED",
                    Message = "SealForge is running with a locally generated self-signed TLS certificate. This mode is for local, demo, or lab environments only — do NOT use in production.",
                    Severity = HealthWarningSeverity.Warning
                });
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

        return warnings;
    }

    private static void AddTokenHealthWarnings(
        List<HealthWarning> warnings,
        Dtos.TokenHealthSnapshot snapshot)
    {
        // ── Endpoint unreachable ───────────────────────────────
        if (!snapshot.EndpointReachable)
        {
            warnings.Add(new HealthWarning
            {
                Code = "TOKEN_STATUS_UNAVAILABLE",
                Message = snapshot.UnreachableMessage
                    ?? "Unable to reach token status endpoint — hardware token health cannot be assessed.",
                Severity = HealthWarningSeverity.Warning
            });
            // When unreachable, we cannot evaluate PIN / token / thumbprint;
            // still check soft-locked keys from the DB.
        }
        else
        {
            // ── PIN secret file checks ─────────────────────────
            if (!snapshot.PinSecretFileConfigured || !snapshot.PinSecretFileExists
                || !snapshot.PinSecretFileReadable || !snapshot.PinSecretFileHasContent)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "PIN_SECRET_MISSING",
                    Message = "PIN secret provider is not configured or the secret file is inaccessible. Signing operations that require PIN will fail.",
                    Severity = HealthWarningSeverity.Critical
                });
            }
            else if (snapshot.PinSecretFileExists && snapshot.PinSecretFileReadable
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

            // ── Token-status checks ────────────────────────────
            switch (snapshot.Status)
            {
                case Dtos.HardwareTokenStatus.NotDetected:
                    warnings.Add(new HealthWarning
                    {
                        Code = "TOKEN_NOT_DETECTED",
                        Message = "Hardware token not detected. Ensure the device is connected and accessible to the PKCS#11 module.",
                        Severity = HealthWarningSeverity.Warning
                    });
                    break;

                case Dtos.HardwareTokenStatus.NotConfigured:
                    warnings.Add(new HealthWarning
                    {
                        Code = "TOKEN_NOT_CONFIGURED",
                        Message = "Hardware token configuration is incomplete. The PKCS#11 module path or token label may not be set.",
                        Severity = HealthWarningSeverity.Critical
                    });
                    break;

                case Dtos.HardwareTokenStatus.Unavailable:
                    warnings.Add(new HealthWarning
                    {
                        Code = "PKCS11_MODULE_MISSING_UNLOADABLE",
                        Message = "PKCS#11 module is missing, unloadable, or does not expose the expected interface. Key access via hardware token is unavailable.",
                        Severity = HealthWarningSeverity.Critical
                    });
                    break;

                // Detected — no warning needed, token is healthy
            }

            // ── Certificate thumbprint mismatch ────────────────
            if (snapshot.CertificateThumbprintMatches == false)
            {
                warnings.Add(new HealthWarning
                {
                    Code = "CERT_THUMBPRINT_MISMATCH",
                    Message = "The token certificate thumbprint does not match the configured signing certificate. Signing operations may fail or produce unexpected results.",
                    Severity = HealthWarningSeverity.Critical
                });
            }
        }

        // ── Soft-locked key access instances ──────────────────
        // Evaluate from DB regardless of endpoint reachability.
        if (snapshot.SoftLockedKeyCount > 0)
        {
            var message = snapshot.SoftLockedKeyCount == 1
                ? "1 signing token key access instance is soft-locked and requires admin review for re-enablement."
                : $"{snapshot.SoftLockedKeyCount} signing token key access instances are soft-locked and require admin review for re-enablement.";

            warnings.Add(new HealthWarning
            {
                Code = "TOKEN_SOFT_LOCK_ADMIN_REVIEW",
                Message = message,
                Severity = HealthWarningSeverity.Critical
            });
        }
    }
}
