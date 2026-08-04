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

    // Aliases keep deployments created by early V1 previews readable without weakening fallbacks.
    public const string LegacyPerJobPostDownloadExpiryKey = "artifacts.per_job_post_download_expiry";
    public const string LegacySessionIdleTimeoutKey = "session.idle_timeout";
    public const string LegacySessionAbsoluteLifetimeKey = "session.absolute_lifetime";
    public const string LegacyMfaFreshnessWindowKey = "mfa.freshness_window";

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
        MfaFreshnessWindow: TimeSpan.FromMinutes(MfaFreshnessWindowDefaultMinutes));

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
            PerJobPostDownloadExpiryMaximumMinutes,
            Aliases: [LegacyPerJobPostDownloadExpiryKey]),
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
            SessionIdleTimeoutMaximumMinutes,
            Aliases: [LegacySessionIdleTimeoutKey]),
        new(
            SessionAbsoluteLifetimeKey,
            "Interactive session absolute lifetime",
            "Hard maximum lifetime of an interactive session; activity cannot extend it.",
            "Minutes",
            SessionAbsoluteLifetimeDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            SessionAbsoluteLifetimeMinimumMinutes,
            SessionAbsoluteLifetimeMaximumMinutes,
            Aliases: [LegacySessionAbsoluteLifetimeKey]),
        new(
            MfaFreshnessWindowKey,
            "High-risk MFA freshness window",
            "How long a successful MFA verification authorizes high-risk actions.",
            "Minutes",
            MfaFreshnessWindowDefaultMinutes.ToString(CultureInfo.InvariantCulture),
            MfaFreshnessWindowMinimumMinutes,
            MfaFreshnessWindowMaximumMinutes,
            Aliases: [LegacyMfaFreshnessWindowKey])
    ];

    public static RuntimeConfigurationDefinition GetDefinition(string key)
        => Definitions.First(definition => string.Equals(definition.Key, key, StringComparison.Ordinal));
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
    IReadOnlyList<string>? Aliases = null)
{
    public IReadOnlyList<string> AllKeys
        => [Key, .. Aliases ?? []];
}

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
    TimeSpan MfaFreshnessWindow)
{
    public static RuntimeConfigurationSnapshot Defaults => RuntimeConfigurationDefaults.DefaultSnapshot;
}

public sealed record RuntimeConfigurationChange(
    string Key,
    string OldValue,
    string NewValue,
    bool Changed);
