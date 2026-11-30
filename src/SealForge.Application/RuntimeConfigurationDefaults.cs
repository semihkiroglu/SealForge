using System.Globalization;

namespace SealForge.Application;

/// <summary>
/// Runtime configuration keys, bounds, and fallback values shared by the Web and Worker hosts.
/// Values are persisted as invariant-culture strings in the runtime_configurations table.
/// </summary>
public static class RuntimeConfigurationDefaults
{
    public const string DebugRetentionKey = "artifacts.debug_retention";
    public const string PinPersistKey = "token.pin_persist";
    public const string NeverDownloadedTtlKey = "artifacts.retention.never_downloaded_ttl";
    public const string PostDownloadTtlKey = "artifacts.retention.post_download_ttl";
    public const string FailedInputTtlKey = "artifacts.retention.failed_input_ttl";
    public const string PerJobPostDownloadExpiryKey = "artifacts.retention.per_job_post_download_expiry";
    public const string SweepIntervalKey = "artifacts.retention.sweep_interval";
    public const string SessionIdleTimeoutKey = "auth.session_idle_timeout";
    public const string SessionAbsoluteLifetimeKey = "auth.session_absolute_lifetime";
    public const string MfaFreshnessWindowKey = "auth.mfa_freshness_window";
    public const string TimestampUrlKey = "signing.timestamp_url";
    public const string Pkcs11ModulesKey = "pkcs11.modules";
    public const string IncludeOpenScKey = "pkcs11.include_opensc";
    public const string DisplayTimeZoneKey = "display.time_zone";

    public const int MinutesPerHour = 60;
    public const int MinutesPerDay = 24 * MinutesPerHour;

    public const int NeverDownloadedTtlDefaultMinutes = MinutesPerDay;
    public const int NeverDownloadedTtlMinimumMinutes = 60;
    public const int NeverDownloadedTtlMaximumMinutes = 30 * MinutesPerDay;

    public const int PostDownloadTtlDefaultMinutes = 60;
    public const int PostDownloadTtlMinimumMinutes = 5;
    public const int PostDownloadTtlMaximumMinutes = 7 * MinutesPerDay;

    public const int FailedInputTtlDefaultMinutes = MinutesPerDay;
    public const int FailedInputTtlMinimumMinutes = 60;
    public const int FailedInputTtlMaximumMinutes = 30 * MinutesPerDay;

    public const int PerJobPostDownloadExpiryDefaultMinutes = 30;
    public const int PerJobPostDownloadExpiryMinimumMinutes = 5;
    public const int PerJobPostDownloadExpiryMaximumMinutes = 7 * MinutesPerDay;

    public const int SweepIntervalDefaultMinutes = 15;
    public const int SweepIntervalMinimumMinutes = 1;
    public const int SweepIntervalMaximumMinutes = 60;

    public const int SessionIdleTimeoutDefaultMinutes = 15;
    public const int SessionIdleTimeoutMinimumMinutes = 5;
    public const int SessionIdleTimeoutMaximumMinutes = 60;

    public const int SessionAbsoluteLifetimeDefaultMinutes = 60;
    public const int SessionAbsoluteLifetimeMinimumMinutes = 30;
    public const int SessionAbsoluteLifetimeMaximumMinutes = 24 * MinutesPerHour;

    public const int MfaFreshnessWindowDefaultMinutes = 5;
    public const int MfaFreshnessWindowMinimumMinutes = 1;
    public const int MfaFreshnessWindowMaximumMinutes = 60;

    // The timestamp authority has no default: signing is fail-closed until an
    // operator explicitly configures an RFC 3161 endpoint.
    public const int TimestampUrlMaximumLength = 2048;

    public const string Pkcs11ModulesDefault = "";
    // Bound by the runtime_configuration.Value column length (4000).
    public const int Pkcs11ModulesMaximumLength = 4000;

    public const bool IncludeOpenScDefault = true;
    public const string DisplayTimeZoneDefault = "UTC";

    public static readonly RuntimeConfigurationSnapshot DefaultSnapshot = new(
        DebugRetention: false,
        PinPersist: false,
        NeverDownloadedTtl: TimeSpan.FromMinutes(NeverDownloadedTtlDefaultMinutes),
        PostDownloadTtl: TimeSpan.FromMinutes(PostDownloadTtlDefaultMinutes),
        FailedInputTtl: TimeSpan.FromMinutes(FailedInputTtlDefaultMinutes),
        PerJobPostDownloadExpiry: TimeSpan.FromMinutes(PerJobPostDownloadExpiryDefaultMinutes),
        SweepInterval: TimeSpan.FromMinutes(SweepIntervalDefaultMinutes),
        SessionIdleTimeout: TimeSpan.FromMinutes(SessionIdleTimeoutDefaultMinutes),
        SessionAbsoluteLifetime: TimeSpan.FromMinutes(SessionAbsoluteLifetimeDefaultMinutes),
        MfaFreshnessWindow: TimeSpan.FromMinutes(MfaFreshnessWindowDefaultMinutes),
        TimestampUrl: string.Empty,
        Pkcs11Modules: Pkcs11ModulesDefault,
        IncludeOpenSc: IncludeOpenScDefault,
        DisplayTimeZone: DisplayTimeZoneDefault);

    public static IReadOnlyList<RuntimeConfigurationDefinition> Definitions { get; } =
    [
        new(
            DebugRetentionKey,
            "Debug retention mode",
            "Keep artifacts for debugging; disables automatic artifact deletion.",
            "Boolean",
            "false",
            null,
            null,
            IsBoolean: true),
        new(
            PinPersistKey,
            "Persist encrypted token PIN",
            "Keep the worker RSA private key and encrypted PIN blob across worker restarts.",
            "Boolean",
            "false",
            null,
            null,
            IsBoolean: true),
        new(
            NeverDownloadedTtlKey,
            "Never-downloaded artifact retention",
            "How long an artifact may remain pending before it is deleted.",
            "Minutes",
            NeverDownloadedTtlDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            NeverDownloadedTtlMinimumMinutes,
            NeverDownloadedTtlMaximumMinutes),
        new(
            PostDownloadTtlKey,
            "Post-download artifact retention",
            "Fallback retention for artifacts after a successful download.",
            "Minutes",
            PostDownloadTtlDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            PostDownloadTtlMinimumMinutes,
            PostDownloadTtlMaximumMinutes),
        new(
            FailedInputTtlKey,
            "Failed-input artifact retention",
            "How long failed input artifacts are retained for diagnostics.",
            "Minutes",
            FailedInputTtlDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            FailedInputTtlMinimumMinutes,
            FailedInputTtlMaximumMinutes),
        new(
            PerJobPostDownloadExpiryKey,
            "Per-job post-download expiry",
            "Retention applied when a job is marked as downloaded.",
            "Minutes",
            PerJobPostDownloadExpiryDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            PerJobPostDownloadExpiryMinimumMinutes,
            PerJobPostDownloadExpiryMaximumMinutes),
        new(
            SweepIntervalKey,
            "Artifact retention sweep interval",
            "How often the worker checks for expired artifacts.",
            "Minutes",
            SweepIntervalDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            SweepIntervalMinimumMinutes,
            SweepIntervalMaximumMinutes),
        new(
            SessionIdleTimeoutKey,
            "Interactive session idle timeout",
            "Maximum time without a server-validated activity signal.",
            "Minutes",
            SessionIdleTimeoutDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            SessionIdleTimeoutMinimumMinutes,
            SessionIdleTimeoutMaximumMinutes),
        new(
            SessionAbsoluteLifetimeKey,
            "Interactive session absolute lifetime",
            "Hard maximum lifetime of an interactive session; activity cannot extend it.",
            "Minutes",
            SessionAbsoluteLifetimeDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            SessionAbsoluteLifetimeMinimumMinutes,
            SessionAbsoluteLifetimeMaximumMinutes),
        new(
            MfaFreshnessWindowKey,
            "High-risk MFA freshness window",
            "How long a successful MFA verification authorizes high-risk actions.",
            "Minutes",
            MfaFreshnessWindowDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            MfaFreshnessWindowMinimumMinutes,
            MfaFreshnessWindowMaximumMinutes),
        new(
            TimestampUrlKey,
            "RFC 3161 timestamp authority URL",
            "Timestamp authority used for signed artifacts. Empty blocks signing because timestamping is mandatory.",
            "Text",
            string.Empty,
            null,
            null,
            IsText: true,
            MaximumLength: TimestampUrlMaximumLength),
        new(
            Pkcs11ModulesKey,
            "PKCS#11 modules",
            "Absolute Linux .so module paths, one per line. The bundled OpenSC module is controlled separately.",
            "Text",
            Pkcs11ModulesDefault,
            null,
            null,
            IsText: true,
            MaximumLength: Pkcs11ModulesMaximumLength),
        new(
            IncludeOpenScKey,
            "Bundled OpenSC module",
            "Scan the OpenSC PKCS#11 module bundled in the worker image in addition to the selected modules.",
            "Boolean",
            "true",
            null,
            null,
            IsBoolean: true),
        new(
            DisplayTimeZoneKey,
            "Application display time zone",
            "Time zone used for user-visible timestamps and zone-less time input.",
            "IANA time zone",
            DisplayTimeZoneDefault,
            null,
            null,
            IsText: true,
            MaximumLength: 128)
    ];

    public static RuntimeConfigurationDefinition GetDefinition(string key)
        => Definitions.FirstOrDefault(definition => string.Equals(definition.Key, key, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Unknown runtime configuration key '{key}'.", nameof(key));
}

public sealed record RuntimeConfigurationDefinition(
    string Key,
    string DisplayName,
    string Description,
    string Unit,
    string DefaultValue,
    int? Minimum,
    int? Maximum,
    bool IsBoolean = false,
    bool IsText = false,
    int? MaximumLength = null);

public sealed record RuntimeConfigurationSnapshot(
    bool DebugRetention,
    bool PinPersist,
    TimeSpan NeverDownloadedTtl,
    TimeSpan PostDownloadTtl,
    TimeSpan FailedInputTtl,
    TimeSpan PerJobPostDownloadExpiry,
    TimeSpan SweepInterval,
    TimeSpan SessionIdleTimeout,
    TimeSpan SessionAbsoluteLifetime,
    TimeSpan MfaFreshnessWindow,
    string TimestampUrl = "",
    string Pkcs11Modules = RuntimeConfigurationDefaults.Pkcs11ModulesDefault,
    bool IncludeOpenSc = RuntimeConfigurationDefaults.IncludeOpenScDefault,
    string DisplayTimeZone = RuntimeConfigurationDefaults.DisplayTimeZoneDefault)
{
    public static RuntimeConfigurationSnapshot Defaults => RuntimeConfigurationDefaults.DefaultSnapshot;
}

public sealed record RuntimeConfigurationChange(
    string Key,
    string OldValue,
    string NewValue,
    bool Changed);
