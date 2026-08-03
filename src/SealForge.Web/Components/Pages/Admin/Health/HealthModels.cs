// Health page shared models — used by Index.razor and HealthCardDetailsDialog.razor

namespace SealForge.Web.Components.Pages.Admin.Health;

public sealed record HealthVolumeMetric(
    string Label,
    string Path,
    long? TotalBytes,
    long? AvailableBytes,
    double? UsedPercentage);

public sealed record DetailItem(
    string Label,
    string Value,
    string? SecondaryText = null);

public sealed record LockedInstanceDetail(
    string DisplayName,
    string LockedAt);
