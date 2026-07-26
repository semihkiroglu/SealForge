using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;

namespace SealForge.Tests;

public sealed class InteractiveLoginRateLimitAuditIntegrationTests
{
    [Fact]
    public async Task LoginWithPasswordAsync_WhenRateLimitIsHit_PublishesAuditEventForEachBlockedRequest()
    {
        await using var db = CreateDbContext();
        var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.AuthRealms.Add(realm);
        await db.SaveChangesAsync();

        var auditService = new RecordingAuditService();
        var service = new InteractiveLoginService(
            db,
            new TestInteractiveMfaPolicy(),
            new TestSecretProtector(),
            NullLogger<InteractiveLoginService>.Instance,
            auditService);

        var startedAt = DateTimeOffset.UtcNow;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await service.LoginWithPasswordAsync(
                realm.Id,
                "alice",
                "incorrect-password");
        }

        var rateLimitEvents = auditService.AuditRecords
            .Where(record => record.EventType == AuditEventTypes.LoginRateLimitTriggered)
            .ToList();

        Assert.Equal(2, rateLimitEvents.Count);
        Assert.All(rateLimitEvents, record =>
        {
            Assert.Equal(AuditOutcomes.Blocked, record.Outcome);
            Assert.Equal("alice", record.Metadata!["Username"]);
            Assert.True((TimeSpan)record.Metadata["BlockDuration"]! > TimeSpan.Zero);
            Assert.True((DateTimeOffset)record.Metadata["Timestamp"]! >= startedAt);
        });
    }

    [Fact]
    public async Task LoginWithPasswordAsync_WhenBlockIsCreated_PublishesClientIpUsernameDurationAndTimestamp()
    {
        await using var db = CreateDbContext();
        var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.AuthRealms.Add(realm);
        await db.SaveChangesAsync();

        var publisher = new RecordingRateLimitAuditPublisher();
        var service = new InteractiveLoginService(
            db,
            new TestInteractiveMfaPolicy(),
            new TestSecretProtector(),
            NullLogger<InteractiveLoginService>.Instance,
            new RecordingAuditService(),
            rateLimiter: new InMemoryInteractiveLoginRateLimiter(
                maxFailures: 1,
                blockDurationSeconds: 300),
            rateLimitAuditPublisher: publisher);

        var beforeLogin = DateTimeOffset.UtcNow;
        var result = await service.LoginWithPasswordAsync(
            realm.Id,
            "alice",
            "incorrect-password",
            clientIp: "203.0.113.70");
        var afterLogin = DateTimeOffset.UtcNow;

        Assert.False(result.Success);
        Assert.Contains("Too many login attempts", result.FailureReason, StringComparison.Ordinal);

        var auditEvent = Assert.Single(publisher.Events);
        Assert.Equal("203.0.113.70", auditEvent.IP);
        Assert.Equal("alice", auditEvent.Username);
        Assert.True(auditEvent.BlockDuration > TimeSpan.Zero);
        Assert.True(auditEvent.BlockDuration <= TimeSpan.FromMinutes(5));
        Assert.InRange(auditEvent.Timestamp, beforeLogin, afterLogin);
        Assert.Equal("IpAndUsername", auditEvent.BlockType);
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new SealForgeDbContext(options);
    }

    private sealed class RecordingAuditService : IAuditService
    {
        public List<AuditRecord> AuditRecords { get; } = new();

        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            AuditRecords.Add(record);
            return Task.CompletedTask;
        }

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class RecordingRateLimitAuditPublisher : ILoginRateLimitAuditPublisher
    {
        public List<LoginRateLimitTriggered> Events { get; } = new();

        public Task PublishAsync(
            LoginRateLimitTriggered auditEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }
}
