using SealForge.Application.Interfaces;

namespace SealForge.Application.Services;

/// <summary>
/// V1 health/security warning service. Returns a code-defined set of checks
/// over the current DB/config state. Warnings are representative placeholders
/// for V1 that will be wired to real checks in later iterations.
/// </summary>
public class HealthWarningService : IHealthWarningService
{
    /// <summary>
    /// Returns the complete V1 set of health/security warnings.
    /// </summary>
    public Task<List<HealthWarning>> GetWarningsAsync()
    {
        var warnings = new List<HealthWarning>
        {
            // ── Critical ──────────────────────────────────────
            new()
            {
                Code = "SETUP_INCOMPLETE",
                Message = "Initial setup has not been completed. No admin user exists and the system is not operational. Complete the setup flow via the web UI using the setup code from the Docker logs.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "TOKEN_SOFT_LOCK_ADMIN_REVIEW",
                Message = "One or more signing token key access instances are soft-locked and require admin review for re-enablement.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "PIN_SECRET_MISSING",
                Message = "PIN secret provider is not configured or the secret file is inaccessible. Signing operations that require PIN will fail.",
                Severity = HealthWarningSeverity.Critical
            },
            new()
            {
                Code = "PKCS11_MODULE_MISSING_UNLOADABLE",
                Message = "PKCS#11 module is missing, unloadable, or does not expose the expected interface. Key access via hardware token is unavailable.",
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
            // ── Warning ───────────────────────────────────────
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
            // ── Info ──────────────────────────────────────────
            new()
            {
                Code = "SERVICE_RUNNING",
                Message = "SealForge V1 service is running and accepting requests.",
                Severity = HealthWarningSeverity.Info
            },
        };

        return Task.FromResult(warnings);
    }
}
