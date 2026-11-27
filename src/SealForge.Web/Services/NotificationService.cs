using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;

namespace SealForge.Web.Services;

/// <summary>
/// Maintains the notification list for one interactive Blazor circuit.
/// Health warnings are reconciled against the current active set, while signing
/// notifications are retained in memory and de-duplicated by job and status.
/// </summary>
public sealed class NotificationService : INotificationService
{
    public const int MaxNotificationCount = 20;
    public const int SigningJobScanLimit = 50;
    private const string HealthSource = "Health";

    private static readonly SigningJobStatus[] NotifiableSigningStatuses =
    [
        SigningJobStatus.ReadyForDownload,
        SigningJobStatus.Failed,
        SigningJobStatus.Cancelled,
        SigningJobStatus.BlockedByTokenState,
        SigningJobStatus.Expired
    ];

    private readonly AuthenticationStateProvider _authenticationStateProvider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly List<NotificationItem> _notifications = [];
    private readonly HashSet<string> _seenSigningNotificationKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, SigningJobStatus> _lastKnownSigningStatuses = [];

    public NotificationService(
        AuthenticationStateProvider authenticationStateProvider,
        IServiceScopeFactory scopeFactory)
    {
        _authenticationStateProvider = authenticationStateProvider
            ?? throw new ArgumentNullException(nameof(authenticationStateProvider));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public IReadOnlyList<NotificationItem> Notifications =>
        _notifications
            .OrderByDescending(notification => notification.Timestamp)
            .ToArray();

    public int UnreadCount => _notifications.Count(notification => !notification.IsRead);

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var authenticationState = await _authenticationStateProvider.GetAuthenticationStateAsync();
        var userId = TryGetUserId(authenticationState.User);
        if (!userId.HasValue)
        {
            _notifications.Clear();
            _seenSigningNotificationKeys.Clear();
            _lastKnownSigningStatuses.Clear();
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var healthWarningService = scope.ServiceProvider.GetRequiredService<IHealthWarningService>();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();

        var warnings = await healthWarningService.GetWarningsAsync();
        // Health warnings link to the admin-only health page, so only admins see them.
        var isAdmin = authenticationState.User.HasClaim(
            AuthConstants.AdminRoleClaim,
            AuthConstants.AdminRoleValue);
        var acknowledgedHealthKeys = await db.NotificationAcknowledgements
            .Where(acknowledgement => acknowledgement.UserId == userId.Value &&
                                      acknowledgement.Source == HealthSource)
            .Select(acknowledgement => acknowledgement.Key)
            .ToListAsync(cancellationToken);
        SynchronizeHealthNotifications(warnings, isAdmin, acknowledgedHealthKeys);
        await PruneResolvedHealthAcknowledgementsAsync(db, userId.Value, warnings, isAdmin, cancellationToken);

        var jobs = await db.SigningJobs
            .AsNoTracking()
            .Where(job => job.UserId == userId.Value && NotifiableSigningStatuses.Contains(job.Status))
            .OrderByDescending(job => job.CompletedAt ?? job.CreatedAt)
            .ThenByDescending(job => job.CreatedAt)
            .Take(SigningJobScanLimit)
            .ToListAsync(cancellationToken);
        SynchronizeSigningNotifications(jobs);
        TrimNotifications();
    }

    public async Task MarkAsReadAsync(Guid notificationId)
    {
        var notification = _notifications.FirstOrDefault(item => item.Id == notificationId);
        if (notification is null)
            return;

        notification.MarkAsRead();
        if (notification.Source == NotificationSource.Health)
            await AcknowledgeHealthAsync([notification.Key]);
    }

    public async Task MarkAllAsReadAsync()
    {
        foreach (var notification in _notifications)
            notification.MarkAsRead();

        var healthKeys = _notifications
            .Where(notification => notification.Source == NotificationSource.Health)
            .Select(notification => notification.Key)
            .ToArray();
        await AcknowledgeHealthAsync(healthKeys);
    }

    private async Task AcknowledgeHealthAsync(IReadOnlyCollection<string> keys)
    {
        if (keys.Count == 0)
            return;

        var authenticationState = await _authenticationStateProvider.GetAuthenticationStateAsync();
        var userId = TryGetUserId(authenticationState.User);
        if (!userId.HasValue)
            return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var existing = await db.NotificationAcknowledgements
            .Where(acknowledgement => acknowledgement.UserId == userId.Value &&
                                      acknowledgement.Source == HealthSource &&
                                      keys.Contains(acknowledgement.Key))
            .Select(acknowledgement => acknowledgement.Key)
            .ToListAsync();
        var now = DateTimeOffset.UtcNow;
        foreach (var key in keys)
        {
            if (!existing.Contains(key, StringComparer.Ordinal))
                db.NotificationAcknowledgements.Add(
                    new NotificationAcknowledgement(userId.Value, HealthSource, key, now));
        }

        await db.SaveChangesAsync();
    }

    private void SynchronizeHealthNotifications(
        IReadOnlyCollection<HealthWarning> warnings,
        bool isAdmin,
        IReadOnlyCollection<string> acknowledgedKeys)
    {
        var activeWarnings = isAdmin
            ? warnings
                .Where(warning => warning.Severity == HealthWarningSeverity.Critical)
                .ToDictionary(warning => warning.Code, StringComparer.Ordinal)
            : [];

        foreach (var notification in _notifications
                     .Where(item => item.Source == NotificationSource.Health &&
                                    (!activeWarnings.ContainsKey(item.Key) ||
                                     acknowledgedKeys.Contains(item.Key, StringComparer.Ordinal)))
                     .ToArray())
        {
            _notifications.Remove(notification);
        }

        foreach (var warning in activeWarnings.Values)
        {
            if (acknowledgedKeys.Contains(warning.Code, StringComparer.Ordinal))
                continue;

            var existing = _notifications.FirstOrDefault(item =>
                item.Source == NotificationSource.Health &&
                string.Equals(item.Key, warning.Code, StringComparison.Ordinal));
            if (existing is not null)
            {
                existing.UpdateMessage(warning.Message);
                continue;
            }

            _notifications.Add(new NotificationItem(
                NotificationSource.Health,
                NotificationKind.Critical,
                warning.Code,
                warning.Message,
                warning.Timestamp,
                "/admin/health"));
        }
    }

    private static async Task PruneResolvedHealthAcknowledgementsAsync(
        SealForgeDbContext db,
        Guid userId,
        IReadOnlyCollection<HealthWarning> warnings,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        var activeCodes = isAdmin
            ? warnings
                .Where(warning => warning.Severity == HealthWarningSeverity.Critical)
                .Select(warning => warning.Code)
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var acknowledgements = await db.NotificationAcknowledgements
            .Where(acknowledgement => acknowledgement.UserId == userId &&
                                      acknowledgement.Source == HealthSource)
            .ToListAsync(cancellationToken);
        var resolved = acknowledgements
            .Where(acknowledgement => !activeCodes.Contains(acknowledgement.Key))
            .ToArray();
        if (resolved.Length == 0)
            return;

        // A resolved warning drops its acknowledgement so a recurrence notifies again.
        db.NotificationAcknowledgements.RemoveRange(resolved);
        await db.SaveChangesAsync(cancellationToken);
    }

    private void SynchronizeSigningNotifications(IReadOnlyCollection<SealForge.Domain.Entities.SigningJob> jobs)
    {
        foreach (var job in jobs)
        {
            var statusChanged = !_lastKnownSigningStatuses.TryGetValue(job.Id, out var previousStatus) ||
                                previousStatus != job.Status;
            _lastKnownSigningStatuses[job.Id] = job.Status;

            if (!statusChanged)
                continue;

            var key = CreateSigningNotificationKey(job.Id, job.Status);
            if (!_seenSigningNotificationKeys.Add(key) || !TryCreateSigningNotification(job, key, out var notification))
                continue;

            _notifications.Add(notification);
        }
    }

    private static bool TryCreateSigningNotification(
        SealForge.Domain.Entities.SigningJob job,
        string key,
        out NotificationItem notification)
    {
        var fileName = job.FileName;
        var (kind, message) = job.Status switch
        {
            SigningJobStatus.ReadyForDownload =>
                (NotificationKind.Success, $"Signing completed: {fileName}"),
            SigningJobStatus.Failed =>
                (NotificationKind.Error, $"Signing failed: {fileName}"),
            SigningJobStatus.Cancelled =>
                (NotificationKind.Warning, $"Signing cancelled: {fileName}"),
            SigningJobStatus.BlockedByTokenState =>
                (NotificationKind.Critical, $"Blocked by token state: {fileName}"),
            SigningJobStatus.Expired =>
                (NotificationKind.Warning, $"Signing expired: {fileName}"),
            _ => (NotificationKind.Info, string.Empty)
        };

        if (string.IsNullOrEmpty(message))
        {
            notification = null!;
            return false;
        }

        notification = new NotificationItem(
            NotificationSource.Signing,
            kind,
            key,
            message,
            job.CompletedAt ?? job.CreatedAt,
            "/jobs");
        return true;
    }

    private void TrimNotifications()
    {
        if (_notifications.Count <= MaxNotificationCount)
            return;

        var retained = _notifications
            .OrderByDescending(notification => notification.Timestamp)
            .Take(MaxNotificationCount)
            .ToHashSet();
        _notifications.RemoveAll(notification => !retained.Contains(notification));
    }

    private static string CreateSigningNotificationKey(Guid jobId, SigningJobStatus status) =>
        $"{jobId:N}:{status}";

    private static Guid? TryGetUserId(ClaimsPrincipal principal)
    {
        var rawUserId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(rawUserId, out var userId) ? userId : null;
    }
}
