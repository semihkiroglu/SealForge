using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;
using SealForge.Web.Auth;
using SealForge.Web.Infrastructure;

namespace SealForge.Tests;

public sealed class SessionRevocationStoreTests
{
    [Fact]
    public async Task PersistedRevocation_SurvivesAMissingActivityEntry()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"RevokedSessions-{Guid.NewGuid()}")
            .Options;
        await using var db = new SealForgeDbContext(options);
        var store = new EfSessionRevocationStore(db);
        var userId = Guid.NewGuid();
        var sid = "revoked-session-id";
        var now = DateTimeOffset.UtcNow;

        await store.PersistAsync(sid, userId, "signout", now.AddMinutes(30));
        Assert.True(await store.IsRevokedAsync(sid));

        var activity = new SessionActivityStore(
            new MemoryCache(new MemoryCacheOptions()),
            TimeProvider.System,
            NullLogger<SessionActivityStore>.Instance);
        var service = new SessionManagementService(
            new NoOpAuditService(),
            activity,
            NullLogger<SessionManagementService>.Instance,
            revocationStore: store);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(AuthConstants.SessionIdClaim, sid),
            new Claim(AuthConstants.SessionCreatedAtClaim, now.AddMinutes(-1).ToString("O")),
            new Claim(AuthConstants.LastActivityAtClaim, now.AddMinutes(-1).ToString("O"))
        ], "Test"));

        var result = await service.ValidateAsync(principal, now);

        Assert.False(result.IsValid);
        Assert.Equal(SessionExpiryReason.SessionTimeout, result.ExpiryReason);
    }

    private sealed class NoOpAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
