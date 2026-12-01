using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;
using SealForge.Web.Auth;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class SigningJobActionsTests
{
    [Fact]
    public async Task PendingApproval_IsNotLeasedOrRequeuedByPinRecovery_UntilAdminApproves()
    {
        using var services = CreateServices();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var (job, _, admin, _) = await SeedAsync(db, requireApproval: true);
        var queue = new SigningJobQueueService(db);
        var permissions = new SigningPermissionAuthorizationService(db);
        var actions = services.GetRequiredService<SigningJobActions>();

        Assert.Equal(SigningJobStatus.PendingApproval, job.Status);
        Assert.Equal(0, await queue.RequeueAwaitingPinJobsAsync());
        Assert.Null(await queue.TryAcquireNextQueuedJobAsync("worker", TimeSpan.FromMinutes(5)));
        Assert.False((await permissions.AuthorizeJobAsync(job)).IsAuthorized);

        var result = await actions.ApplyInteractiveAsync(job.Id, Principal(admin.Id), SigningJobAction.Approve, asAdmin: true);
        Assert.Equal(SigningJobStatus.Queued, result.Job!.Status);
        Assert.NotNull(result.Job.ApprovedAt);
        await db.Entry(job).ReloadAsync();
        Assert.True((await permissions.AuthorizeJobAsync(job)).IsAuthorized);
        Assert.Equal(job.Id, (await queue.TryAcquireNextQueuedJobAsync("worker", TimeSpan.FromMinutes(5)))!.Id);
        var audit = await db.AuditEvents.SingleAsync();
        Assert.Equal(AuditEventTypes.JobApproved, audit.EventType);
        Assert.Equal(admin.Id, audit.ActorUserId);
    }

    [Fact]
    public async Task PendingApproval_CannotBeApprovedAfterPermissionChanges_ButCanBeRejected()
    {
        using var services = CreateServices();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var (job, owner, admin, permission) = await SeedAsync(db, requireApproval: true);
        permission.Configure(permission.Name, owner.Id, null, permission.TokenCertificateId, false, true);
        await db.SaveChangesAsync();
        var actions = services.GetRequiredService<SigningJobActions>();

        var approval = await actions.ApplyInteractiveAsync(job.Id, Principal(admin.Id), SigningJobAction.Approve, asAdmin: true);
        Assert.Equal(SigningJobActionOutcome.Conflict, approval.Outcome);
        var rejection = await actions.ApplyInteractiveAsync(job.Id, Principal(admin.Id), SigningJobAction.Reject, asAdmin: true);
        Assert.Equal(SigningJobStatus.Rejected, rejection.Job!.Status);
        Assert.NotNull(rejection.Job.CompletedAt);
        Assert.False(rejection.Job.IsDownloadable);
        Assert.Equal(AuditEventTypes.JobRejected, (await db.AuditEvents.SingleAsync()).EventType);
    }

    [Fact]
    public async Task Cancel_RequiresOwnershipOrLiveAdmin_AndRefusesJobsAlreadyLeased()
    {
        using var services = CreateServices();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var (job, owner, admin, _) = await SeedAsync(db, requireApproval: false);
        var actions = services.GetRequiredService<SigningJobActions>();

        var foreign = await actions.ApplyInteractiveAsync(job.Id, Principal(admin.Id), SigningJobAction.Cancel, asAdmin: false);
        Assert.Equal(SigningJobActionOutcome.NotFound, foreign.Outcome);
        var nonAdmin = await actions.ApplyInteractiveAsync(job.Id, Principal(owner.Id), SigningJobAction.Cancel, asAdmin: true);
        Assert.Equal(SigningJobActionOutcome.Forbidden, nonAdmin.Outcome);
        var queue = new SigningJobQueueService(db);
        Assert.True(await queue.TryAcquireLeaseAsync(job.Id, "worker", TimeSpan.FromMinutes(5)));
        var leased = await actions.ApplyInteractiveAsync(job.Id, Principal(owner.Id), SigningJobAction.Cancel, asAdmin: false);
        Assert.Equal(SigningJobActionOutcome.Conflict, leased.Outcome);
        Assert.True(await queue.TryReleaseLeaseAsync(job.Id, "worker"));
        var cancelled = await actions.ApplyInteractiveAsync(job.Id, Principal(owner.Id), SigningJobAction.Cancel, asAdmin: false);
        Assert.Equal(SigningJobStatus.Cancelled, cancelled.Job!.Status);
        Assert.Null(await queue.TryAcquireNextQueuedJobAsync("worker", TimeSpan.FromMinutes(5)));
        Assert.Equal(owner.Id, (await db.AuditEvents.SingleAsync()).ActorUserId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeaseAndCancellation_RejectStaleWritesInBothOrders(bool workerWins)
    {
        using var services = CreateServices();
        using var firstScope = services.CreateScope();
        using var secondScope = services.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var (job, _, _, _) = await SeedAsync(first, requireApproval: false);
        var workerSnapshot = await second.SigningJobs.SingleAsync();
        var queue = new SigningJobQueueService(second);

        if (workerWins)
        {
            job.Cancel();
            Assert.True(await queue.TryAcquireLeaseAsync(job.Id, "worker", TimeSpan.FromMinutes(5)));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => first.SaveChangesAsync());
        }
        else
        {
            job.Cancel();
            await first.SaveChangesAsync();
            Assert.False(await queue.TryAcquireLeaseAsync(workerSnapshot.Id, "worker", TimeSpan.FromMinutes(5)));
        }
    }

    private static ClaimsPrincipal Principal(Guid id) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, id.ToString()),
            new Claim(AuthConstants.AdminUserIdClaim, id.ToString())
        ], "test"));

    private static ServiceProvider CreateServices()
    {
        var database = Guid.NewGuid().ToString();
        return new ServiceCollection()
            .AddDbContext<SealForgeDbContext>(options => options.UseInMemoryDatabase(database))
            .AddScoped<ISigningPermissionAuthorizationService, SigningPermissionAuthorizationService>()
            .AddSingleton<ISessionAuthorizationGuard, StubSessionAuthorizationGuard>()
            .AddSingleton<SigningJobActions>()
            .BuildServiceProvider();
    }

    private static async Task<(SigningJob Job, User Owner, User Admin, SigningAssignment Permission)> SeedAsync(
        SealForgeDbContext db, bool requireApproval)
    {
        var owner = new User("Owner");
        var admin = new User("Admin", true);
        var token = SigningTestInventory.Token();
        var certificate = SigningTestInventory.Certificate(token);
        var permission = new SigningAssignment("Release");
        permission.Configure("Release", owner.Id, null, certificate.Id, true, requireApproval);
        var job = new SigningJob("job", "app.exe", ArtifactType.Exe);
        job.BindPermission(permission, certificate, token);
        job.Enqueue();
        db.AddRange(owner, admin, token, certificate, permission, job);
        await db.SaveChangesAsync();
        return (job, owner, admin, permission);
    }
}
