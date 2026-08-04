using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// PostgreSQL-backed signing job queue with lease, heartbeat, lease recovery,
/// and single-worker next-job acquisition.
/// Concurrency: 1 (single worker lease at a time). No automatic retry.
/// </summary>
public class SigningJobQueueService
{
    private readonly SealForgeDbContext _context;

    public SigningJobQueueService(SealForgeDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Try to acquire a lease on a queued job. Only succeeds if the job is Queued
    /// and not already leased (or lease is expired).
    /// </summary>
    public async Task<bool> TryAcquireLeaseAsync(
        Guid jobId,
        string workerId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var job = await _context.SigningJobs.FindAsync(new object[] { jobId }, cancellationToken);
        if (job == null)
            return false;

        if (!job.TryAcquireLease(workerId, leaseDuration))
            return false;

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Try to acquire a lease on the next available queued job for single-worker concurrency.
    /// Returns the leased job, or null if no queued job is available.
    /// This method does not lease more than one job to the caller in a single call.
    /// </summary>
    public async Task<SigningJob?> TryAcquireNextQueuedJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;

        var job = await _context.SigningJobs
            .Where(j => j.Status == SigningJobStatus.Queued)
            .Where(j => j.LeasedBy == null || (j.LeaseExpiresAt != null && j.LeaseExpiresAt <= now))
            .OrderBy(j => j.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (job == null)
            return null;

        if (!job.TryAcquireLease(workerId, leaseDuration))
            return null;

        await _context.SaveChangesAsync(cancellationToken);
        return job;
    }

    /// <summary>
    /// Re-queues jobs held for admin approval after the worker confirms that a
    /// usable PIN is available. No job is re-queued while the caller's PIN
    /// preflight is unavailable, preventing a hot retry loop.
    /// </summary>
    public async Task<int> RequeueAwaitingAdminApprovalJobsAsync(
        CancellationToken cancellationToken = default)
    {
        var jobs = await _context.SigningJobs
            .Where(j => j.Status == SigningJobStatus.AwaitingAdminApproval)
            .OrderBy(j => j.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var job in jobs)
            job.RequeueAfterAdminApproval();

        if (jobs.Count > 0)
            await _context.SaveChangesAsync(cancellationToken);

        return jobs.Count;
    }

    /// <summary>
    /// Renew/extend a lease. Only the worker that holds the lease can renew.
    /// </summary>
    public async Task<bool> TryRenewLeaseAsync(
        Guid jobId,
        string workerId,
        TimeSpan extension,
        CancellationToken cancellationToken = default)
    {
        var job = await _context.SigningJobs.FindAsync(new object[] { jobId }, cancellationToken);
        if (job == null)
            return false;

        if (!job.TryRenewLease(workerId, extension))
            return false;

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Release a lease. Only the lease-holding worker can release.
    /// </summary>
    public async Task<bool> TryReleaseLeaseAsync(
        Guid jobId,
        string workerId,
        CancellationToken cancellationToken = default)
    {
        var job = await _context.SigningJobs.FindAsync(new object[] { jobId }, cancellationToken);
        if (job == null)
            return false;

        if (job.LeasedBy != workerId)
            return false;

        job.ReleaseLease();
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
