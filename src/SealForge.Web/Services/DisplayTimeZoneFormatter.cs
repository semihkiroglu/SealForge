using System.Globalization;
using SealForge.Application;
using SealForge.Application.Interfaces;

namespace SealForge.Web.Services;

public sealed class DisplayTimeZoneFormatter(
    IRuntimeConfigurationService? runtimeConfiguration = null)
{
    public TimeZoneInfo CurrentTimeZone =>
        TimeZoneConversion.TryFind(runtimeConfiguration?.Current.DisplayTimeZone, out var timeZone)
            ? timeZone
            : TimeZoneInfo.Utc;

    public string Format(
        DateTimeOffset? timestamp,
        string format = "g",
        string missingValue = "—")
        => timestamp.HasValue
            ? TimeZoneInfo.ConvertTime(timestamp.Value, CurrentTimeZone)
                .ToString(format, CultureInfo.CurrentCulture)
            : missingValue;

    public DateTime ToLocalDate(DateTimeOffset timestamp)
        => TimeZoneInfo.ConvertTime(timestamp, CurrentTimeZone).Date;

    public DateTimeOffset ConvertLocalToUtc(DateTime localTime)
        => TimeZoneConversion.ConvertLocalToUtc(localTime, CurrentTimeZone);
}
