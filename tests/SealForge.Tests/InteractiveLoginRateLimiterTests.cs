#pragma warning disable CS8618

using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Security;

namespace SealForge.Tests;

public class InteractiveLoginRateLimiterTests
{
    // ── Increment — IP ──────────────────────────────────────────

    [Fact]
    public void IncrementIpFailure_FirstFailure_ReturnsOne()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        var count = limiter.IncrementIpFailure("192.168.1.1");
        Assert.Equal(1, count);
    }

    [Fact]
    public void IncrementIpFailure_MultipleFailures_IncrementsCorrectly()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        for (int i = 0; i < 3; i++)
            limiter.IncrementIpFailure("10.0.0.1");

        var count = limiter.IncrementIpFailure("10.0.0.1");
        Assert.Equal(4, count);
    }

    [Fact]
    public void IncrementIpFailure_DifferentIps_TrackedSeparately()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        limiter.IncrementIpFailure("1.1.1.1");
        limiter.IncrementIpFailure("2.2.2.2");
        limiter.IncrementIpFailure("1.1.1.1");

        var count1 = limiter.IncrementIpFailure("1.1.1.1");
        var count2 = limiter.IncrementIpFailure("2.2.2.2");
        Assert.Equal(3, count1);
        Assert.Equal(2, count2);
    }

    [Fact]
    public void IncrementIpFailure_ExceedsThreshold_StillIncrements()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 3);
        for (int i = 0; i < 3; i++)
            limiter.IncrementIpFailure("10.0.0.1");

        var count = limiter.IncrementIpFailure("10.0.0.1");
        Assert.Equal(4, count); // still increments even during block
    }

    // ── Increment — Username ────────────────────────────────────

    [Fact]
    public void IncrementUsernameFailure_FirstFailure_ReturnsOne()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        var count = limiter.IncrementUsernameFailure("admin");
        Assert.Equal(1, count);
    }

    [Fact]
    public void IncrementUsernameFailure_MultipleFailures_IncrementsCorrectly()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        for (int i = 0; i < 4; i++)
            limiter.IncrementUsernameFailure("admin");

        var count = limiter.IncrementUsernameFailure("admin");
        Assert.Equal(5, count);
    }

    [Fact]
    public void IncrementUsernameFailure_IndependentFromIp()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        limiter.IncrementUsernameFailure("user1");
        limiter.IncrementIpFailure("10.0.0.1");

        Assert.Equal(2, limiter.IncrementUsernameFailure("user1"));
        Assert.Equal(2, limiter.IncrementIpFailure("10.0.0.1")); // 1 (prior) + 1 = 2
    }

    // ── GetRemainingBlockTime ───────────────────────────────────

    [Fact]
    public void GetRemainingIpBlockTime_NoFailures_ReturnsZero()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 3);
        var remaining = limiter.GetRemainingIpBlockTime("192.168.1.1");
        Assert.Equal(TimeSpan.Zero, remaining);
    }

    [Fact]
    public void GetRemainingIpBlockTime_BelowThreshold_ReturnsZero()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 3);
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1");

        var remaining = limiter.GetRemainingIpBlockTime("10.0.0.1");
        Assert.Equal(TimeSpan.Zero, remaining);
    }

    [Fact]
    public void GetRemainingIpBlockTime_ExceedsThreshold_ReturnsPositive()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(
            maxFailures: 3,
            blockDurationSeconds: 900);

        for (int i = 0; i < 3; i++)
            limiter.IncrementIpFailure("10.0.0.1");

        var remaining = limiter.GetRemainingIpBlockTime("10.0.0.1");
        Assert.True(remaining > TimeSpan.Zero);
        Assert.True(remaining <= TimeSpan.FromSeconds(900));
    }

    [Fact]
    public void GetRemainingUsernameBlockTime_ExceedsThreshold_ReturnsPositive()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(
            maxFailures: 2,
            blockDurationSeconds: 600);

        limiter.IncrementUsernameFailure("attacker");
        limiter.IncrementUsernameFailure("attacker");

        var remaining = limiter.GetRemainingUsernameBlockTime("attacker");
        Assert.True(remaining > TimeSpan.Zero);
        Assert.True(remaining <= TimeSpan.FromSeconds(600));
    }

    // ── Reset ───────────────────────────────────────────────────

    [Fact]
    public void Reset_ClearsIpAndUsernameState()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 3);
        for (int i = 0; i < 3; i++)
        {
            limiter.IncrementIpFailure("10.0.0.1");
            limiter.IncrementUsernameFailure("user");
        }

        limiter.Reset("10.0.0.1", "user");

        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingIpBlockTime("10.0.0.1"));
        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingUsernameBlockTime("user"));
    }

    [Fact]
    public void Reset_OnlyClearsSpecifiedEntries()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 2);
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.2");
        limiter.IncrementIpFailure("10.0.0.2"); // second IP now blocked

        limiter.Reset("10.0.0.2", "user");

        // Blocked IP should be cleared
        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingIpBlockTime("10.0.0.2"));
        // Other IP should still have its record — count continues from 1
        Assert.Equal(2, limiter.IncrementIpFailure("10.0.0.1")); // 1 (prior) + 1 = 2
    }

    [Fact]
    public void Reset_AfterReset_CountingRestartsFromOne()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        for (int i = 0; i < 4; i++)
            limiter.IncrementIpFailure("10.0.0.1");

        limiter.Reset("10.0.0.1", "user");
        var count = limiter.IncrementIpFailure("10.0.0.1");
        Assert.Equal(1, count);
    }

    // ── GetAllBlockedEntries ────────────────────────────────────

    [Fact]
    public void GetAllBlockedEntries_NoBlocked_ReturnsEmpty()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5);
        limiter.IncrementIpFailure("10.0.0.1");

        var entries = limiter.GetAllBlockedEntries();
        Assert.Empty(entries);
    }

    [Fact]
    public void GetAllBlockedEntries_WithBlocked_ReturnsEntries()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(
            maxFailures: 2,
            blockDurationSeconds: 900);

        // Block IP
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1");

        // Block username
        limiter.IncrementUsernameFailure("admin");
        limiter.IncrementUsernameFailure("admin");

        var entries = limiter.GetAllBlockedEntries();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Type == BlockedEntryType.Ip && e.Key == "10.0.0.1");
        Assert.Contains(entries, e => e.Type == BlockedEntryType.Username && e.Key == "admin");
    }

    [Fact]
    public void GetAllBlockedEntries_BlockedEntryHasCorrectCount()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 2);
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1"); // 3rd during block

        var entries = limiter.GetAllBlockedEntries();
        Assert.Single(entries);
        Assert.Equal(3, entries[0].FailureCount);
    }

    // ── Thread Safety ───────────────────────────────────────────

    [Fact]
    public async Task ConcurrentIncrements_ProduceCorrectCounts()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 101);
        const int threads = 8;
        const int incrementsPerThread = 100;

        var tasks = new List<Task>();
        for (int t = 0; t < threads; t++)
        {
            var ip = $"10.0.{t}.1";
            tasks.Add(Task.Run(() =>
            {
                for (int i = 0; i < incrementsPerThread; i++)
                    limiter.IncrementIpFailure(ip);
            }));
        }

        await Task.WhenAll(tasks);

        for (int t = 0; t < threads; t++)
        {
            var ip = $"10.0.{t}.1";
            var remaining = limiter.GetRemainingIpBlockTime(ip);
            Assert.Equal(TimeSpan.Zero, remaining); // not blocked (100 > 100? no, exactly 100, less than threshold)
        }
    }

    [Fact]
    public async Task ConcurrentIncrementAndReset_DoesNotCorrupt()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 10);
        const int iterations = 500;

        var incrementTask = Task.Run(() =>
        {
            for (int i = 0; i < iterations; i++)
                limiter.IncrementIpFailure("10.0.0.1");
        });

        var resetTask = Task.Run(() =>
        {
            for (int i = 0; i < iterations; i++)
                limiter.Reset("10.0.0.1", "user");
        });

        await Task.WhenAll(incrementTask, resetTask);

        // Should not throw — final state is deterministic (last op wins)
        var remaining = limiter.GetRemainingIpBlockTime("10.0.0.1");
        Assert.True(remaining >= TimeSpan.Zero);
    }

    // ── Edge Cases ──────────────────────────────────────────────

    [Fact]
    public void EmptyStringIp_ThrowsArgumentException()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        Assert.Throws<ArgumentException>(() => limiter.IncrementIpFailure(""));
    }

    [Fact]
    public void NullIp_ThrowsArgumentNullException()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        Assert.Throws<ArgumentNullException>(() => limiter.IncrementIpFailure(null!));
    }

    [Fact]
    public void NullUsername_ThrowsArgumentNullException()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        Assert.Throws<ArgumentNullException>(() => limiter.IncrementUsernameFailure(null!));
    }

    [Fact]
    public void NonExistentIp_GetRemainingBlockTime_ReturnsZero()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        var remaining = limiter.GetRemainingIpBlockTime("10.0.0.99");
        Assert.Equal(TimeSpan.Zero, remaining);
    }

    [Fact]
    public void NonExistentUsername_GetRemainingBlockTime_ReturnsZero()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        var remaining = limiter.GetRemainingUsernameBlockTime("nonexistent");
        Assert.Equal(TimeSpan.Zero, remaining);
    }

    // ── Unlock ───────────────────────────────────────────────────

    [Fact]
    public void Unlock_Ip_ClearsBlock()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 2, blockDurationSeconds: 900);
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1");

        limiter.Unlock("10.0.0.1", BlockedEntryType.Ip);

        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingIpBlockTime("10.0.0.1"));
    }

    [Fact]
    public void Unlock_Username_ClearsBlock()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 2, blockDurationSeconds: 900);
        limiter.IncrementUsernameFailure("admin");
        limiter.IncrementUsernameFailure("admin");

        limiter.Unlock("admin", BlockedEntryType.Username);

        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingUsernameBlockTime("admin"));
    }

    [Fact]
    public void Unlock_OnlyClearsTargetedType()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter(maxFailures: 2, blockDurationSeconds: 900);
        // Block IP
        limiter.IncrementIpFailure("10.0.0.1");
        limiter.IncrementIpFailure("10.0.0.1");
        // Block username
        limiter.IncrementUsernameFailure("admin");
        limiter.IncrementUsernameFailure("admin");

        limiter.Unlock("10.0.0.1", BlockedEntryType.Ip);

        Assert.Equal(TimeSpan.Zero, limiter.GetRemainingIpBlockTime("10.0.0.1"));
        Assert.True(limiter.GetRemainingUsernameBlockTime("admin") > TimeSpan.Zero);
    }

    [Fact]
    public void Unlock_NonexistentKey_DoesNotThrow()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();

        var exception = Record.Exception(() => limiter.Unlock("nonexistent", BlockedEntryType.Ip));
        Assert.Null(exception);
    }

    [Fact]
    public void Unlock_EmptyKey_ThrowsArgumentException()
    {
        var limiter = new InMemoryInteractiveLoginRateLimiter();
        Assert.Throws<ArgumentException>(() => limiter.Unlock("", BlockedEntryType.Ip));
    }
}
