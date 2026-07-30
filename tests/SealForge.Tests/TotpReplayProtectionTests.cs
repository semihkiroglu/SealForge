using Microsoft.EntityFrameworkCore;
using OtpNet;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;
using SealForge.Web.Services;
using Testcontainers.PostgreSql;

namespace SealForge.Tests;

public sealed class TotpReplayProtectionTests : IAsyncLifetime
{
    private const string InitialSecret = "JBSWY3DPEHPK3PXP";
    private const string RotatedSecret = "KRUGS4ZANFZSAYJA";
    private static readonly DateTimeOffset VerificationTime = new(2026, 7, 30, 12, 34, 45, TimeSpan.Zero);

    private readonly PostgreSqlContainer _container = PostgreSqlFixture.CreateContainer();
    private readonly PassthroughSecretProtector _protector = new();
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task VerifyAndConsumeAsync_SequentialReuseOfAcceptedCodeIsRejected()
    {
        var stateId = await CreateEnrolledMfaStateAsync(InitialSecret);
        var code = ComputeCode(InitialSecret, VerificationTime);

        await using var db = CreateDbContext();
        var verifier = CreateVerifier(db);

        var first = await verifier.VerifyAndConsumeAsync(stateId, code);
        var replay = await verifier.VerifyAndConsumeAsync(stateId, code);

        Assert.Equal(TotpVerificationOutcome.Accepted, first.Outcome);
        Assert.Equal(TotpVerificationOutcome.ReplayDetected, replay.Outcome);

        var persisted = await db.MfaStates.AsNoTracking().SingleAsync(state => state.Id == stateId);
        Assert.Equal(first.MatchedTimeStep, persisted.LastAcceptedTimeStep);
        Assert.Equal(persisted.ReplayStateVersion, persisted.LastAcceptedReplayStateVersion);
    }

    [Fact]
    public async Task VerifyAndConsumeAsync_ConcurrentRequestsYieldExactlyOneAcceptanceWithPostgreSql()
    {
        var stateId = await CreateEnrolledMfaStateAsync(InitialSecret);
        var code = ComputeCode(InitialSecret, VerificationTime);

        await using var firstDb = CreateDbContext();
        await using var secondDb = CreateDbContext();
        var firstVerifier = CreateVerifier(firstDb);
        var secondVerifier = CreateVerifier(secondDb);

        var outcomes = await Task.WhenAll(
            firstVerifier.VerifyAndConsumeAsync(stateId, code),
            secondVerifier.VerifyAndConsumeAsync(stateId, code));

        Assert.Equal(1, outcomes.Count(result => result.Outcome == TotpVerificationOutcome.Accepted));
        Assert.Equal(1, outcomes.Count(result => result.Outcome == TotpVerificationOutcome.ReplayDetected));
    }

    [Fact]
    public async Task VerifyEnrollmentCode_UsesDeterministicAsymmetricWindowFromInjectedClock()
    {
        await using var db = CreateDbContext();
        var verifier = CreateVerifier(db);

        var current = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime));
        var previousOne = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime.AddSeconds(-30)));
        var previousTwo = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime.AddSeconds(-60)));
        var futureOne = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime.AddSeconds(30)));
        var expired = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime.AddSeconds(-90)));
        var tooFarFuture = verifier.VerifyEnrollmentCode(InitialSecret, ComputeCode(InitialSecret, VerificationTime.AddSeconds(60)));

        Assert.All(
            new[] { current, previousOne, previousTwo, futureOne },
            result => Assert.Equal(TotpVerificationOutcome.Accepted, result.Outcome));
        Assert.Equal(TotpVerificationOutcome.InvalidCode, expired.Outcome);
        Assert.Equal(TotpVerificationOutcome.InvalidCode, tooFarFuture.Outcome);
    }

    [Fact]
    public async Task VerifyEnrollmentCode_DoesNotConsumeProposedCredentialStep()
    {
        await using var db = CreateDbContext();
        var verifier = CreateVerifier(db);
        var code = ComputeCode(InitialSecret, VerificationTime);

        var first = verifier.VerifyEnrollmentCode(InitialSecret, code);
        var repeatedConfirmation = verifier.VerifyEnrollmentCode(InitialSecret, code);

        Assert.Equal(TotpVerificationOutcome.Accepted, first.Outcome);
        Assert.Equal(TotpVerificationOutcome.Accepted, repeatedConfirmation.Outcome);
    }

    [Fact]
    public async Task VerifyAndConsumeAsync_SecretRotationResetsReplayStateForNewCredential()
    {
        var stateId = await CreateEnrolledMfaStateAsync(InitialSecret);
        var initialCode = ComputeCode(InitialSecret, VerificationTime);
        Guid initialReplayStateVersion;

        await using (var initialDb = CreateDbContext())
        {
            var verifier = CreateVerifier(initialDb);
            var accepted = await verifier.VerifyAndConsumeAsync(stateId, initialCode);
            Assert.Equal(TotpVerificationOutcome.Accepted, accepted.Outcome);

            initialReplayStateVersion = (await initialDb.MfaStates.AsNoTracking()
                .SingleAsync(state => state.Id == stateId)).ReplayStateVersion;
        }

        await using (var rotationDb = CreateDbContext())
        {
            var state = await rotationDb.MfaStates.SingleAsync(candidate => candidate.Id == stateId);
            state.SetProtectedTotpData(_protector.Protect(RotatedSecret));
            await rotationDb.SaveChangesAsync();
        }

        await using (var verificationDb = CreateDbContext())
        {
            var rotated = await verificationDb.MfaStates.AsNoTracking()
                .SingleAsync(state => state.Id == stateId);
            Assert.Null(rotated.LastAcceptedTimeStep);
            Assert.NotEqual(initialReplayStateVersion, rotated.ReplayStateVersion);

            var verifier = CreateVerifier(verificationDb);
            var acceptedAfterRotation = await verifier.VerifyAndConsumeAsync(
                stateId,
                ComputeCode(RotatedSecret, VerificationTime));

            Assert.Equal(TotpVerificationOutcome.Accepted, acceptedAfterRotation.Outcome);
        }
    }

    [Fact]
    public async Task MarkResetRequired_ClearsCredentialAndReplayState()
    {
        var stateId = await CreateEnrolledMfaStateAsync(InitialSecret);
        Guid consumedReplayStateVersion;

        await using (var consumingDb = CreateDbContext())
        {
            var verifier = CreateVerifier(consumingDb);
            var accepted = await verifier.VerifyAndConsumeAsync(
                stateId,
                ComputeCode(InitialSecret, VerificationTime));
            Assert.Equal(TotpVerificationOutcome.Accepted, accepted.Outcome);

            consumedReplayStateVersion = (await consumingDb.MfaStates.AsNoTracking()
                .SingleAsync(state => state.Id == stateId)).ReplayStateVersion;
        }

        await using (var resetDb = CreateDbContext())
        {
            var state = await resetDb.MfaStates.SingleAsync(candidate => candidate.Id == stateId);
            state.MarkResetRequired();
            await resetDb.SaveChangesAsync();
        }

        await using var verificationDb = CreateDbContext();
        var reset = await verificationDb.MfaStates.AsNoTracking().SingleAsync(state => state.Id == stateId);
        Assert.True(reset.ResetRequired);
        Assert.False(reset.Enrolled);
        Assert.Null(reset.MfaProtectedData);
        Assert.Null(reset.LastAcceptedReplayStateVersion);
        Assert.Null(reset.LastAcceptedTimeStep);
        Assert.NotEqual(consumedReplayStateVersion, reset.ReplayStateVersion);
    }

    private SealForgeDbContext CreateDbContext()
        => new(PostgreSqlFixture.CreateOptions(_connectionString));

    private TotpVerificationService CreateVerifier(SealForgeDbContext db)
        => new(db, _protector, new FixedTimeProvider(VerificationTime));

    private async Task<Guid> CreateEnrolledMfaStateAsync(string secret)
    {
        await using var db = CreateDbContext();
        var state = new MfaState(Guid.NewGuid());
        state.MarkEnrolled(_protector.Protect(secret));
        db.MfaStates.Add(state);
        await db.SaveChangesAsync();
        return state.Id;
    }

    private static string ComputeCode(string secret, DateTimeOffset timestamp)
    {
        var totp = new Totp(
            Base32Encoding.ToBytes(secret),
            step: 30,
            mode: OtpHashMode.Sha1,
            totpSize: 6);
        return totp.ComputeTotp(timestamp.UtcDateTime);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class PassthroughSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string protectedValue) => protectedValue;
    }
}

public sealed class AdminMfaStepUpRateLimiterTests
{
    [Fact]
    public void RegisterFailure_BlocksEitherSharedSessionOrSharedAccount()
    {
        var limiter = new InMemoryAdminMfaStepUpRateLimiter(
            maxFailures: 3,
            failureWindowSeconds: 300,
            blockDurationSeconds: 900);
        var firstAdmin = Guid.NewGuid();
        var secondAdmin = Guid.NewGuid();

        limiter.RegisterFailure(firstAdmin, "session-a");
        limiter.RegisterFailure(firstAdmin, "session-a");
        var sessionBlock = limiter.RegisterFailure(secondAdmin, "session-a");

        Assert.True(sessionBlock.IsBlocked);
        Assert.True(limiter.GetStatus(secondAdmin, "session-a").IsBlocked);
        Assert.False(limiter.GetStatus(secondAdmin, "session-b").IsBlocked);

        var accountBlock = limiter.RegisterFailure(firstAdmin, "session-b");

        Assert.True(accountBlock.IsBlocked);
        Assert.True(limiter.GetStatus(firstAdmin, "session-c").IsBlocked);
    }
}

public sealed class AdminMfaResetStepUpServiceTests
{
    [Fact]
    public async Task VerifyAsync_LockoutIsAuditedWithoutOtpOrSecretValues()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new SealForgeDbContext(options);
        var adminUserId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var mfaState = new MfaState(adminUserId);
        mfaState.MarkEnrolled("protected-test-secret");
        db.MfaStates.Add(mfaState);
        await db.SaveChangesAsync();

        var audit = new TestAuditService();
        var verifier = new StubTotpVerificationService(TotpVerificationOutcome.InvalidCode);
        var limiter = new InMemoryAdminMfaStepUpRateLimiter(
            maxFailures: 3,
            failureWindowSeconds: 300,
            blockDurationSeconds: 900);
        var service = new AdminMfaResetStepUpService(db, verifier, limiter, audit);
        const string attemptedOtp = "123456";

        var first = await service.VerifyAsync(adminUserId, "session-a", targetUserId, attemptedOtp);
        var second = await service.VerifyAsync(adminUserId, "session-a", targetUserId, attemptedOtp);
        var lockout = await service.VerifyAsync(adminUserId, "session-a", targetUserId, attemptedOtp);
        var blocked = await service.VerifyAsync(adminUserId, "session-a", targetUserId, attemptedOtp);

        Assert.Equal(AdminMfaStepUpOutcome.InvalidCode, first.Outcome);
        Assert.Equal(AdminMfaStepUpOutcome.InvalidCode, second.Outcome);
        Assert.Equal(AdminMfaStepUpOutcome.RateLimited, lockout.Outcome);
        Assert.Equal(AdminMfaStepUpOutcome.RateLimited, blocked.Outcome);
        Assert.Equal(3, verifier.ConsumeCalls);
        Assert.Contains(audit.Records, record =>
            record.EventType == AuditEventTypes.MfaResetStepUpLockout &&
            record.Outcome == AuditOutcomes.RateLimited);

        var auditText = string.Join(
            "|",
            audit.Records
                .SelectMany(record => record.Metadata is null
                    ? Enumerable.Empty<object?>()
                    : record.Metadata.Values)
                .Select(value => value?.ToString()));
        Assert.DoesNotContain(attemptedOtp, auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("protected-test-secret", auditText, StringComparison.Ordinal);
    }

    private sealed class StubTotpVerificationService(TotpVerificationOutcome outcome) : ITotpVerificationService
    {
        public int ConsumeCalls { get; private set; }

        public TotpVerificationResult VerifyEnrollmentCode(string base32Secret, string totpCode)
            => new(outcome, null);

        public Task<TotpVerificationResult> VerifyAndConsumeAsync(
            Guid mfaStateId,
            string totpCode,
            CancellationToken cancellationToken = default)
        {
            ConsumeCalls++;
            return Task.FromResult(new TotpVerificationResult(outcome, null));
        }
    }

    private sealed class TestAuditService : IAuditService
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}

public sealed class TotpVerificationPolicySourceTests
{
    [Theory]
    [InlineData("Auth/InteractiveLoginService.cs", "ITotpVerificationService")]
    [InlineData("Components/Pages/Setup.razor", "ITotpVerificationService")]
    [InlineData("Components/Pages/MfaReenroll.razor", "ITotpVerificationService")]
    [InlineData("Components/Pages/Admin/MfaReset/Index.razor", "AdminMfaResetStepUpService")]
    public void TotpEntryPoint_UsesCentralVerificationPolicy(string relativePath, string expectedService)
    {
        var content = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "SealForge.Web", relativePath));

        Assert.Contains(expectedService, content, StringComparison.Ordinal);
        Assert.DoesNotContain(".VerifyTotp(", content, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate SealForge.sln from the test output directory.");
    }
}
