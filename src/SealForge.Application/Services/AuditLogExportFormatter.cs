using System.Globalization;
using System.Text;
using System.Text.Json;
using SealForge.Domain.Entities;
using SealForge.Domain.Security;

namespace SealForge.Application.Services;

/// <summary>
/// Produces bounded, audit-sanitized CSV/JSON exports for admin audit downloads.
/// Source IPs are deliberately excluded from the export even though they remain
/// available to authorized administrators in the database-backed audit view.
/// </summary>
public static class AuditLogExportFormatter
{
    public const int MaxExportRecords = 10_000;

    private const string UtcTimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    public static IReadOnlyList<AuditLogExportRow> CreateRows(
        IEnumerable<AuditEvent> events,
        int maxRecords = MaxExportRecords)
    {
        ArgumentNullException.ThrowIfNull(events);

        if (maxRecords < 1)
            throw new ArgumentOutOfRangeException(nameof(maxRecords), "Export limit must be at least one record.");

        var boundedLimit = Math.Min(maxRecords, MaxExportRecords);
        return events
            .Take(boundedLimit)
            .Select(ToRow)
            .ToList();
    }

    public static string ToJson(IEnumerable<AuditEvent> events, int maxRecords = MaxExportRecords)
    {
        var rows = CreateRows(events, maxRecords);
        return JsonSerializer.Serialize(rows, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    public static string ToCsv(IEnumerable<AuditEvent> events, int maxRecords = MaxExportRecords)
    {
        var rows = CreateRows(events, maxRecords);
        var builder = new StringBuilder();
        builder.AppendLine("Id,OccurredAtUtc,Category,EventType,Outcome,ActorType,ActorUserId,ActorApiClientId,Endpoint,HttpMethod,HttpStatus,JobId,ClientCorrelationId,RequestId,SanitizedData");

        foreach (var row in rows)
        {
            builder.AppendLine(string.Join(',',
                CsvEscape(row.Id.ToString()),
                CsvEscape(row.OccurredAtUtc),
                CsvEscape(row.Category),
                CsvEscape(row.EventType),
                CsvEscape(row.Outcome),
                CsvEscape(row.ActorType),
                CsvEscape(row.ActorUserId?.ToString()),
                CsvEscape(row.ActorApiClientId?.ToString()),
                CsvEscape(row.Endpoint),
                CsvEscape(row.HttpMethod),
                CsvEscape(row.HttpStatus?.ToString(CultureInfo.InvariantCulture)),
                CsvEscape(row.JobId?.ToString()),
                CsvEscape(row.ClientCorrelationId),
                CsvEscape(row.RequestId),
                CsvEscape(row.SanitizedData)));
        }

        return builder.ToString();
    }

    private static AuditLogExportRow ToRow(AuditEvent auditEvent)
    {
        return new AuditLogExportRow(
            auditEvent.Id,
            auditEvent.OccurredAt.ToUniversalTime().ToString(UtcTimestampFormat, CultureInfo.InvariantCulture),
            Sanitize(auditEvent.Category),
            Sanitize(auditEvent.EventType),
            Sanitize(auditEvent.Outcome),
            Sanitize(auditEvent.ActorType),
            auditEvent.ActorUserId,
            auditEvent.ActorApiClientId,
            Sanitize(auditEvent.Endpoint),
            Sanitize(auditEvent.HttpMethod),
            auditEvent.HttpStatus,
            auditEvent.JobId,
            Sanitize(auditEvent.ClientCorrelationId),
            Sanitize(auditEvent.RequestId),
            SensitiveDataSanitizer.Sanitize(auditEvent.SanitizedData));
    }

    private static string? Sanitize(string? value) =>
        value is null ? null : SensitiveDataSanitizer.Sanitize(value);

    private static string CsvEscape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;

        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}

/// <summary>
/// Export schema. SourceIp is intentionally absent so an export cannot disclose
/// client IP addresses. SanitizedData is re-sanitized at serialization time to
/// protect exports of legacy rows created before the current sanitizer existed.
/// </summary>
public sealed record AuditLogExportRow(
    Guid Id,
    string OccurredAtUtc,
    string? Category,
    string? EventType,
    string? Outcome,
    string? ActorType,
    Guid? ActorUserId,
    Guid? ActorApiClientId,
    string? Endpoint,
    string? HttpMethod,
    int? HttpStatus,
    Guid? JobId,
    string? ClientCorrelationId,
    string? RequestId,
    string SanitizedData);
