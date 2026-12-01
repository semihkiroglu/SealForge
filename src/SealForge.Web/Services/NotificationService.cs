using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Domain.Security;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;

namespace SealForge.Web.Services;

public sealed class NotificationService(
    AuthenticationStateProvider authenticationStateProvider,
    IServiceScopeFactory scopeFactory) : INotificationService, IDisposable
{
    public const int MaxNotificationCount = 20;
    private const int SigningJobBatchSize = 50;

    private static readonly SigningJobStatus[] NotifiableSigningStatuses =
    [
        SigningJobStatus.ReadyForDownload,
        SigningJobStatus.Failed,
        SigningJobStatus.Cancelled,
        SigningJobStatus.Rejected,
        SigningJobStatus.BlockedByTokenState,
        SigningJobStatus.Expired
    ];

    private readonly SemaphoreSlim _updateLock = new(1);

    public IReadOnlyList<NotificationItem> Notifications { get; private set; } = [];
    public int UnreadCount { get; private set; }
    public event Action? ReadStateChanged;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _updateLock.WaitAsync(cancellationToken);
        try
        {
            var (userId, isAdmin) = await GetIdentityAsync();
            if (userId is null)
            {
                Notifications = [];
                UnreadCount = 0;
                return;
            }

            try
            {
                await RefreshCoreAsync(userId.Value, isAdmin, cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                   { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "notifications" })
            {
                // Another tab created the same notice. Refresh from the committed rows.
                await RefreshCoreAsync(userId.Value, isAdmin, cancellationToken);
            }
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public async Task<(IReadOnlyList<NotificationItem> Items, int Total)> GetHistoryAsync(
        int offset,
        int limit,
        CancellationToken cancellationToken = default,
        string? searchText = null,
        bool? isRead = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null)
    {
        var (userId, isAdmin) = await GetIdentityAsync();
        if (userId is null)
            return ([], 0);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var query = VisibleEntries(db, userId.Value, isAdmin).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            var search = searchText.Trim().ToLower();
            query = query.Where(entry => entry.Message.ToLower().Contains(search));
        }
        if (isRead.HasValue)
            query = query.Where(entry => (entry.ReadAt != null) == isRead.Value);
        if (fromUtc.HasValue)
            query = query.Where(entry => entry.Timestamp >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(entry => entry.Timestamp < toUtc.Value);

        var total = await query.CountAsync(cancellationToken);
        var entries = await NewestFirst(query).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return (entries.Select(ToItem).ToArray(), total);
    }

    public Task<bool> SetReadAsync(Guid notificationId, bool isRead, CancellationToken cancellationToken = default) =>
        UpdateReadStateAsync(notificationId, isRead, cancellationToken);

    public async Task MarkAllAsReadAsync(CancellationToken cancellationToken = default) =>
        await UpdateReadStateAsync(null, true, cancellationToken);

    private async Task<bool> UpdateReadStateAsync(Guid? id, bool isRead, CancellationToken ct)
    {
        await _updateLock.WaitAsync(ct);
        try
        {
            var (userId, isAdmin) = await GetIdentityAsync();
            if (userId is null)
                return false;

            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var query = VisibleEntries(db, userId.Value, isAdmin);
            var entries = await (id.HasValue ? query.Where(entry => entry.Id == id.Value)
                : query.Where(entry => entry.ReadAt == null)).ToListAsync(ct);
            if (id.HasValue && entries.Count == 0)
                return false;
            var now = DateTimeOffset.UtcNow;
            foreach (var entry in entries)
                entry.SetRead(isRead, now);
            await db.SaveChangesAsync(ct);
            await LoadMenuAsync(db, userId.Value, isAdmin, ct);
        }
        finally
        {
            _updateLock.Release();
        }

        ReadStateChanged?.Invoke();
        return true;
    }

    private async Task RefreshCoreAsync(Guid userId, bool isAdmin, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        if (isAdmin)
        {
            var health = scope.ServiceProvider.GetRequiredService<IHealthWarningService>();
            await SynchronizeHealthAsync(db, userId, await health.GetWarningsAsync(), ct);
        }

        var jobs = await db.SigningJobs.AsNoTracking()
            .Where(job => job.UserId == userId && job.ApiClientId == null &&
                NotifiableSigningStatuses.Contains(job.Status) &&
                !db.Notifications.Any(entry => entry.UserId == userId && entry.JobId == job.Id && entry.JobStatus == job.Status))
            .OrderByDescending(job => job.CompletedAt ?? job.CreatedAt)
            .ThenByDescending(job => job.Id)
            .Take(SigningJobBatchSize)
            .ToListAsync(ct);
        foreach (var job in jobs)
            db.Notifications.Add(NotificationEntry.ForSigning(userId, job, SigningMessage(job)));

        await db.SaveChangesAsync(ct);
        await LoadMenuAsync(db, userId, isAdmin, ct);
    }

    private static async Task SynchronizeHealthAsync(SealForgeDbContext db, Guid userId,
        IReadOnlyCollection<HealthWarning> warnings, CancellationToken ct)
    {
        var active = warnings.Where(warning => warning.Severity == HealthWarningSeverity.Critical)
            .ToDictionary(warning => warning.Code, StringComparer.Ordinal);
        var known = await db.Notifications.Where(entry => entry.UserId == userId &&
            entry.HealthCode != null && entry.ResolvedAt == null).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in known)
        {
            if (active.Remove(entry.HealthCode!, out var warning))
                entry.UpdateHealthMessage(SensitiveDataSanitizer.Sanitize(warning.Message));
            else
                entry.Resolve(now);
        }
        foreach (var warning in active.Values)
            db.Notifications.Add(NotificationEntry.ForHealth(userId, warning.Code,
                SensitiveDataSanitizer.Sanitize(warning.Message), warning.Timestamp));
    }

    private async Task LoadMenuAsync(SealForgeDbContext db, Guid userId, bool isAdmin, CancellationToken ct)
    {
        var query = VisibleEntries(db, userId, isAdmin).AsNoTracking()
            .Where(entry => entry.ReadAt == null && entry.ResolvedAt == null);
        var count = await query.CountAsync(ct);
        var items = await NewestFirst(query).Take(MaxNotificationCount).ToListAsync(ct);
        Notifications = items.Select(ToItem).ToArray();
        UnreadCount = count;
    }

    private static IQueryable<NotificationEntry> VisibleEntries(SealForgeDbContext db, Guid userId, bool isAdmin) =>
        db.Notifications.Where(entry => entry.UserId == userId && (isAdmin || entry.JobId != null));

    private static IOrderedQueryable<NotificationEntry> NewestFirst(IQueryable<NotificationEntry> query) =>
        query.OrderByDescending(entry => entry.Timestamp).ThenByDescending(entry => entry.Id);

    private static string SigningMessage(SigningJob job) => job.Status switch
    {
        SigningJobStatus.ReadyForDownload => $"Signing completed: {job.FileName}",
        SigningJobStatus.Failed => $"Signing failed: {job.FileName}",
        SigningJobStatus.Cancelled => $"Signing cancelled: {job.FileName}",
        SigningJobStatus.Rejected => $"Signing rejected: {job.FileName}",
        SigningJobStatus.BlockedByTokenState => $"Blocked by token state: {job.FileName}",
        SigningJobStatus.Expired => $"Signing expired: {job.FileName}",
        _ => throw new InvalidOperationException($"Unexpected notification status: {job.Status}.")
    };

    private static NotificationItem ToItem(NotificationEntry entry) => new(
        entry.Id,
        entry.JobId.HasValue ? NotificationSource.Signing : NotificationSource.Health,
        entry.JobStatus switch
        {
            SigningJobStatus.ReadyForDownload => NotificationKind.Success,
            SigningJobStatus.Failed => NotificationKind.Error,
            SigningJobStatus.Cancelled or SigningJobStatus.Rejected or SigningJobStatus.Expired => NotificationKind.Warning,
            _ => NotificationKind.Critical
        },
        entry.HealthCode ?? $"{entry.JobId:N}:{entry.JobStatus}",
        entry.Message,
        entry.Timestamp,
        entry.JobId is { } jobId ? $"/jobs?jobId={jobId}" : "/admin/health",
        entry.ReadAt.HasValue,
        entry.ResolvedAt.HasValue);

    private async Task<(Guid? UserId, bool IsAdmin)> GetIdentityAsync()
    {
        var principal = (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        if (principal.Identity is not { IsAuthenticated: true } ||
            !principal.HasClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive) ||
            !principal.HasClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue) ||
            !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return (null, false);

        return (userId, principal.IsInRole("InteractiveUser") &&
            principal.HasClaim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue));
    }

    public void Dispose() => _updateLock.Dispose();
}
