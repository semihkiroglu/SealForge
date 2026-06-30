using System.Text.Json;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Security;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Default EF-backed audit/access writer.
/// All metadata is key-filtered and value-sanitized before persistence.
/// </summary>
public sealed class DefaultAuditService : IAuditService
{
    private readonly SealForgeDbContext _db;

    public DefaultAuditService(SealForgeDbContext db)
    {
        _db = db;
    }

    public async Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
    {
        var auditEvent = new AuditEvent(
            record.Category,
            record.EventType,
            record.Outcome,
            record.ActorType,
            record.ActorUserId,
            record.ActorApiClientId,
            record.SourceIp,
            record.Endpoint,
            record.HttpMethod,
            record.HttpStatus,
            record.JobId,
            record.ClientCorrelationId,
            record.RequestId,
            SerializeMetadata(record.Metadata));

        _db.AuditEvents.Add(auditEvent);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default)
    {
        var accessEvent = new AccessEvent(
            record.EventType,
            record.Outcome,
            record.ActorType,
            record.ActorUserId,
            record.ActorApiClientId,
            record.SourceIp,
            record.Endpoint,
            record.HttpMethod,
            record.HttpStatus,
            record.JobId,
            record.ClientCorrelationId,
            record.RequestId,
            SerializeMetadata(record.Metadata));

        _db.AccessEvents.Add(accessEvent);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static string SerializeMetadata(IReadOnlyDictionary<string, object?>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
            return string.Empty;

        var mutable = metadata.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var sanitizedFields = AuditEvent.SanitizeFields(mutable);
        var json = JsonSerializer.Serialize(sanitizedFields, new JsonSerializerOptions
        {
            WriteIndented = false
        });
        return SensitiveDataSanitizer.Sanitize(json);
    }
}
