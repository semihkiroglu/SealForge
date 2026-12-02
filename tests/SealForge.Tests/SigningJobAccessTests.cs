using Microsoft.EntityFrameworkCore;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class SigningJobAccessTests
{
    [Fact]
    public async Task VisibleToInteractiveUser_IncludesOwnAndOwnedClientJobsOnly()
    {
        await using var db = NewDb();
        var fixture = await SeedAsync(db);

        var visible = await db.SigningJobs.AsNoTracking()
            .VisibleToInteractiveUser(db, fixture.Owner.Id)
            .Select(job => job.ExternalJobId)
            .ToListAsync();

        Assert.Equal(
            new[] { "own-job", "owned-client-job" },
            visible.OrderBy(value => value, StringComparer.Ordinal));
    }

    [Fact]
    public async Task VisibleToInteractiveUser_ExcludesDeletedOwnedClientJobs()
    {
        await using var db = NewDb();
        var fixture = await SeedAsync(db);

        var visible = await db.SigningJobs.AsNoTracking()
            .VisibleToInteractiveUser(db, fixture.Owner.Id)
            .Select(job => job.ExternalJobId)
            .ToListAsync();

        Assert.DoesNotContain("deleted-client-job", visible);
        Assert.Contains("owned-client-job", visible);
    }

    [Fact]
    public async Task VisibleToInteractiveUser_ExcludesUnownedAndAmbiguousJobs()
    {
        await using var db = NewDb();
        var fixture = await SeedAsync(db);

        var visible = await db.SigningJobs.AsNoTracking()
            .VisibleToInteractiveUser(db, fixture.Owner.Id)
            .Select(job => job.ExternalJobId)
            .ToListAsync();

        Assert.DoesNotContain("unowned-job", visible);
        Assert.DoesNotContain("ambiguous-job", visible);
    }

    private static SealForgeDbContext NewDb() =>
        new(new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"visibility-{Guid.NewGuid():N}")
            .Options);

    private static async Task<Fixture> SeedAsync(SealForgeDbContext db)
    {
        var owner = new User("Owner");
        var other = new User("Other");
        var token = SigningTestInventory.Token();
        var certificate = SigningTestInventory.Certificate(token);

        var ownedClient = new ApiClient("Owned Client", "owned", "hash", "submit");
        ownedClient.AssignOwner(owner.Id);
        var foreignClient = new ApiClient("Foreign Client", "foreign", "hash", "submit");
        foreignClient.AssignOwner(other.Id);
        var deletedClient = new ApiClient("Deleted Client", "deleted", "hash", "submit");
        deletedClient.AssignOwner(owner.Id);
        deletedClient.Delete();

        var ownedPermission = SigningTestInventory.Permission(certificate, apiClientId: ownedClient.Id);
        var foreignPermission = SigningTestInventory.Permission(certificate, apiClientId: foreignClient.Id);
        var deletedPermission = SigningTestInventory.Permission(certificate, apiClientId: deletedClient.Id);

        var ownJob = CreateUserJob("own-job", owner.Id);
        var foreignUserJob = CreateUserJob("foreign-user-job", other.Id);
        var unownedJob = CreateUnownedJob("unowned-job");
        var ownedClientJob = CreateClientJob("owned-client-job", ownedPermission, certificate, token);
        var foreignClientJob = CreateClientJob("foreign-client-job", foreignPermission, certificate, token);
        var deletedClientJob = CreateClientJob("deleted-client-job", deletedPermission, certificate, token);

        // Force ambiguous ownership without going through the domain API.
        var ambiguousJob = CreateUserJob("ambiguous-job", owner.Id);

        db.AddRange(owner, other, token, certificate, ownedClient, foreignClient, deletedClient,
            ownedPermission, foreignPermission, deletedPermission,
            ownJob, foreignUserJob, unownedJob, ownedClientJob, foreignClientJob, deletedClientJob,
            ambiguousJob);
        await db.SaveChangesAsync();

        db.Entry(ambiguousJob).Property(job => job.ApiClientId).CurrentValue = ownedClient.Id;
        await db.SaveChangesAsync();

        return new Fixture(owner, deletedClient);
    }

    private static SigningJob CreateUserJob(string externalJobId, Guid userId)
    {
        var job = new SigningJob(externalJobId, $"{externalJobId}.exe", ArtifactType.Exe);
        job.AssignToUser(userId);
        job.Enqueue();
        return job;
    }

    private static SigningJob CreateUnownedJob(string externalJobId)
    {
        var job = new SigningJob(externalJobId, $"{externalJobId}.exe", ArtifactType.Exe);
        job.Enqueue();
        return job;
    }

    private static SigningJob CreateClientJob(
        string externalJobId,
        SigningAssignment permission,
        TokenCertificate certificate,
        RegisteredToken token)
    {
        var job = new SigningJob(externalJobId, $"{externalJobId}.exe", ArtifactType.Exe);
        job.BindPermission(permission, certificate, token);
        job.Enqueue();
        return job;
    }

    private sealed record Fixture(User Owner, ApiClient DeletedClient);
}
