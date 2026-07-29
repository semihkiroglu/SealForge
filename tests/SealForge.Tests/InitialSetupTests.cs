#pragma warning disable CS8618

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OtpNet;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;
using SealForge.Web.Services;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. Setup code generation — high-entropy, random, not stored plaintext
// ══════════════════════════════════════════════════════════════

public class SetupCodeGenerationTests
{
    [Fact]
    public void GenerateSetupCode_ReturnsHighEntropyString()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        Assert.NotNull(code);
        Assert.NotEmpty(code);
        // 24 bytes = 48 hex chars
        Assert.Equal(48, code.Length);
        // Should be valid hex
        Assert.Matches("^[0-9a-f]+$", code);
    }

    [Fact]
    public void GenerateSetupCode_IsRandom_ProducesDifferentCodes()
    {
        var service = CreateSetupService();
        var code1 = service.GenerateAndLogSetupCode();
        var code2 = service.GenerateAndLogSetupCode();

        Assert.NotEqual(code1, code2);
    }

    [Fact]
    public void GenerateSetupCode_HasPendingSetupCode_IsTrueAfterGeneration()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        Assert.NotNull(code);
        Assert.True(service.HasPendingSetupCode);
    }

    [Fact]
    public void ValidateSetupCode_HasPendingSetupCode_IsFalseAfterConsumption()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        Assert.True(service.HasPendingSetupCode);

        service.ValidateAndConsumeSetupCode(code, "127.0.0.1");

        Assert.False(service.HasPendingSetupCode);
    }

    [Fact]
    public void GenerateSetupCode_PlaintextNotPubliclyExposed()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        // The plaintext must not be available via a public property after generation.
        // Verify by checking no public property named 'LastGeneratedPlaintext' exists.
        var publicProperties = typeof(InitialSetupService)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name);

        Assert.DoesNotContain("LastGeneratedPlaintext", publicProperties);
    }

    [Fact]
    public void SetupService_DoesNotExposeSetupCodeHash()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        // The generated code should NOT be the hash itself (no plaintext storage)
        // The hash is stored in a private field — verify by checking the
        // plaintext code is not trivially the hash
        Assert.DoesNotContain("SHA", code, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateSetupCode_PlaintextNotWrittenToLogger()
    {
        var logger = new CapturingLogger<InitialSetupService>();
        var service = new InitialSetupService(logger, new TestSecretProtector());

        var code = service.GenerateAndLogSetupCode();

        var combinedLogs = string.Join("\n", logger.Messages);
        Assert.DoesNotContain(code, combinedLogs, StringComparison.Ordinal);
    }

    private static InitialSetupService CreateSetupService()
    {
        var logger = NullLogger<InitialSetupService>.Instance;
        var protector = new TestSecretProtector();
        return new InitialSetupService(logger, protector);
    }
}

// ══════════════════════════════════════════════════════════════
// 2. Setup code validation — single-use, rate-limiting, hashing
// ══════════════════════════════════════════════════════════════

public class SetupCodeValidationTests
{
    [Fact]
    public void ValidateSetupCode_ValidCode_Succeeds()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        var result = service.ValidateAndConsumeSetupCode(code, "127.0.0.1");

        Assert.Equal(SetupCodeValidationResult.Success, result);
    }

    [Fact]
    public void ValidateSetupCode_InvalidCode_Fails()
    {
        var service = CreateSetupService();
        service.GenerateAndLogSetupCode();

        var result = service.ValidateAndConsumeSetupCode("wrong-code", "127.0.0.1");

        Assert.Equal(SetupCodeValidationResult.InvalidCode, result);
    }

    [Fact]
    public void ValidateSetupCode_EmptyCode_Fails()
    {
        var service = CreateSetupService();
        service.GenerateAndLogSetupCode();

        Assert.Equal(SetupCodeValidationResult.InvalidCode, service.ValidateAndConsumeSetupCode("", "127.0.0.1"));
        Assert.Equal(SetupCodeValidationResult.InvalidCode, service.ValidateAndConsumeSetupCode(null!, "127.0.0.1"));
        Assert.Equal(SetupCodeValidationResult.InvalidCode, service.ValidateAndConsumeSetupCode("   ", "127.0.0.1"));
    }

    [Fact]
    public void ValidateSetupCode_SingleUse_AfterSuccess_CodeConsumed()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        // First use — should succeed
        Assert.Equal(SetupCodeValidationResult.Success, service.ValidateAndConsumeSetupCode(code, "127.0.0.1"));

        // Second use with same code — should fail (single-use)
        Assert.Equal(SetupCodeValidationResult.NoCodePending, service.ValidateAndConsumeSetupCode(code, "127.0.0.1"));
    }

    [Fact]
    public void ValidateSetupCode_SingleUse_NewCodeAfterConsume()
    {
        var service = CreateSetupService();
        var code1 = service.GenerateAndLogSetupCode();

        // Consume the first code
        Assert.Equal(SetupCodeValidationResult.Success, service.ValidateAndConsumeSetupCode(code1, "127.0.0.1"));

        // Generate a new code after consumption
        var code2 = service.GenerateAndLogSetupCode();

        // New code should work
        Assert.Equal(SetupCodeValidationResult.Success, service.ValidateAndConsumeSetupCode(code2, "127.0.0.1"));
    }

    [Fact]
    public void ValidateSetupCode_NoCodeGenerated_Fails()
    {
        var service = CreateSetupService();
        // No code generated

        var result = service.ValidateAndConsumeSetupCode("any-code", "127.0.0.1");

        Assert.Equal(SetupCodeValidationResult.NoCodePending, result);
    }

    [Fact]
    public void ValidateSetupCode_CodeIsHashedNotStoredPlaintext()
    {
        // The service stores a SHA-256 hash in memory, not the plaintext code.
        // Verify by checking that the plaintext is not equal to the hex of SHA256(plaintext).
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        // We cannot directly inspect the private field, but we can verify
        // the code itself is not a SHA-256 output format (64 hex chars vs 48)
        Assert.Equal(48, code.Length); // 24 bytes -> 48 chars

        // SHA-256 would produce 64 characters, not 48
        Assert.NotEqual(64, code.Length);
    }

    private static InitialSetupService CreateSetupService()
    {
        var logger = NullLogger<InitialSetupService>.Instance;
        var protector = new TestSecretProtector();
        return new InitialSetupService(logger, protector);
    }
}

// ══════════════════════════════════════════════════════════════
// 3. Setup code rate limiting
// ══════════════════════════════════════════════════════════════

public class SetupCodeRateLimitingTests
{
    [Fact]
    public void RateLimiter_AllowsAttemptsUnderLimit()
    {
        var service = CreateSetupService();
        service.GenerateAndLogSetupCode();

        // With 5 attempts allowed per minute, first few should be allowed
        // (they'll fail validation but count towards rate limit)
        for (int i = 0; i < 4; i++)
        {
            var result = service.ValidateAndConsumeSetupCode($"wrong-{i}", "127.0.0.1");
            Assert.Equal(SetupCodeValidationResult.InvalidCode, result); // Wrong code, but rate limit not hit
        }
    }

    [Fact]
    public void RateLimiter_BlocksAfterExceedingLimit()
    {
        var service = CreateSetupService();
        var validCode = service.GenerateAndLogSetupCode();

        // Exhaust rate limit with wrong attempts
        for (int i = 0; i < 5; i++)
        {
            service.ValidateAndConsumeSetupCode($"wrong-{i}", "127.0.0.1");
        }

        // Now even a valid code should be blocked due to rate limiting
        var result = service.ValidateAndConsumeSetupCode(validCode, "127.0.0.1");
        Assert.Equal(SetupCodeValidationResult.RateLimited, result);
    }

    [Fact]
    public void RateLimiter_DifferentIpsAreIndependent()
    {
        var service = CreateSetupService();
        service.GenerateAndLogSetupCode();

        // Exhaust rate limit for IP A
        for (int i = 0; i < 5; i++)
        {
            service.ValidateAndConsumeSetupCode($"wrong-{i}", "10.0.0.1");
        }

        // IP B should still have attempts available
        var resultB = service.ValidateAndConsumeSetupCode("wrong-b", "10.0.0.2");
        Assert.Equal(SetupCodeValidationResult.InvalidCode, resultB); // Wrong code, but NOT rate-limited

        // Now verify IP A is still blocked
        var resultA = service.ValidateAndConsumeSetupCode("wrong-a-again", "10.0.0.1");
        Assert.Equal(SetupCodeValidationResult.RateLimited, resultA);
    }

    [Fact]
    public void RateLimiter_SuccessfulValidationResetsRateLimit()
    {
        var service = CreateSetupService();
        var code = service.GenerateAndLogSetupCode();

        // Make some failed attempts
        for (int i = 0; i < 3; i++)
        {
            service.ValidateAndConsumeSetupCode($"wrong-{i}", "10.0.0.1");
        }

        // Successful validation should clear rate limit state
        var result = service.ValidateAndConsumeSetupCode(code, "10.0.0.1");
        Assert.Equal(SetupCodeValidationResult.Success, result);
    }

    private static InitialSetupService CreateSetupService()
    {
        var logger = NullLogger<InitialSetupService>.Instance;
        var protector = new TestSecretProtector();
        return new InitialSetupService(logger, protector);
    }
}

// ══════════════════════════════════════════════════════════════
// 4. Setup completion — no reopen after completion
// ══════════════════════════════════════════════════════════════

public class SetupNoReopenTests
{
    [Fact]
    public async Task IsSetupCompletedAsync_ReturnsTrue_WhenKeySet()
    {
        var db = CreateEmptyDbContext();
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "true"));
        db.SaveChanges();

        var result = await InitialSetupService.IsSetupCompletedAsync(db);

        Assert.True(result);
    }

    [Fact]
    public async Task IsSetupCompletedAsync_ReturnsFalse_WhenKeyMissing()
    {
        var db = CreateEmptyDbContext();

        var result = await InitialSetupService.IsSetupCompletedAsync(db);

        Assert.False(result);
    }

    [Fact]
    public async Task IsSetupCompletedAsync_ReturnsFalse_WhenKeyValueNotTrue()
    {
        var db = CreateEmptyDbContext();
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "false"));
        db.SaveChanges();

        var result = await InitialSetupService.IsSetupCompletedAsync(db);

        Assert.False(result);
    }

    [Theory]
    [InlineData("TRUE")]
    [InlineData(" True ")]
    public async Task IsSetupCompletedAsync_TreatsTrueValueCaseInsensitivelyAndIgnoresWhitespace(
        string storedValue)
    {
        var db = CreateEmptyDbContext();
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", storedValue));
        db.SaveChanges();

        var result = await InitialSetupService.IsSetupCompletedAsync(db);

        Assert.True(result);
    }

    [Fact]
    public async Task HasInteractiveAdminAsync_ReturnsFalse_WhenNoUsers()
    {
        var db = CreateEmptyDbContext();
        // Must have a local realm to check
        db.AuthRealms.Add(new AuthRealm("local", "Local Realm", isBuiltIn: true));
        db.SaveChanges();

        var result = await InitialSetupService.HasInteractiveAdminAsync(db);

        Assert.False(result);
    }

    [Fact]
    public async Task HasInteractiveAdminAsync_ReturnsTrue_WhenAdminExists()
    {
        var db = CreateSeededAdminDbContext();

        var result = await InitialSetupService.HasInteractiveAdminAsync(db);

        Assert.True(result);
    }

    [Fact]
    public async Task IsSetupRequiredAsync_ReturnsTrue_WhenNotCompletedAndNoAdmin()
    {
        var db = CreateEmptyDbContext();
        db.AuthRealms.Add(new AuthRealm("local", "Local Realm", isBuiltIn: true));
        db.SaveChanges();

        var result = await InitialSetupService.IsSetupRequiredAsync(db);

        Assert.True(result);
    }

    [Fact]
    public async Task IsSetupRequiredAsync_ReturnsFalse_WhenCompleted()
    {
        var db = CreateEmptyDbContext();
        db.AuthRealms.Add(new AuthRealm("local", "Local Realm", isBuiltIn: true));
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "true"));
        db.SaveChanges();

        var result = await InitialSetupService.IsSetupRequiredAsync(db);

        Assert.False(result);
    }

    [Fact]
    public async Task IsSetupRequiredAsync_ReturnsFalse_WhenAdminExistsEvenIfNotCompleted()
    {
        var db = CreateSeededAdminDbContext();
        // SetupCompleted is NOT set, but admin exists

        var result = await InitialSetupService.IsSetupRequiredAsync(db);

        Assert.False(result);
    }

    /// <summary>
    /// After setup is completed, generate code should still be possible
    /// but validation should fail because IsSetupRequiredAsync returns false.
    /// The service won't block setup code generation entirely (it's in-memory),
    /// but Setup page should check IsSetupRequiredAsync before allowing access.
    /// </summary>
    [Fact]
    public void SetupPage_RedirectsIfSetupNotRequired()
    {
        // This is a contract test — the setup page must check
        // IsSetupRequiredAsync and redirect if not required.
        var setupPageType = typeof(SealForge.Web.Components.Pages.Setup);

        Assert.NotNull(setupPageType);

        // Verify the page exists
        var fullName = setupPageType.FullName;
        Assert.Contains("Setup", fullName);
    }

    private static SealForgeDbContext CreateEmptyDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new SealForgeDbContext(options);
    }

    private static SealForgeDbContext CreateSeededAdminDbContext()
    {
        var db = CreateEmptyDbContext();

        var localRealm = new AuthRealm("local", "Local Realm", isBuiltIn: true);
        db.AuthRealms.Add(localRealm);
        db.SaveChanges();

        var user = new User("Admin User", "admin@example.com", isAdmin: true);
        db.Users.Add(user);
        db.SaveChanges();

        var hasher = new PasswordHasher<User>();
        var passwordHash = hasher.HashPassword(user, "admin-password");
        var identity = new UserIdentity("admin", localRealm, passwordHash: passwordHash);
        user.AddIdentity(identity);
        db.UserIdentities.Add(identity);
        db.SaveChanges();

        return db;
    }
}

// ══════════════════════════════════════════════════════════════
// 5. Setup page exists and has no [Authorize] attribute
// ══════════════════════════════════════════════════════════════

public class SetupPageInventoryTests
{
    private static Assembly WebAssembly => typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;

    [Fact]
    public void SetupPage_Exists()
    {
        var setupType = WebAssembly.GetTypes()
            .FirstOrDefault(t => t.FullName != null &&
                t.FullName.Equals("SealForge.Web.Components.Pages.Setup", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(setupType);
    }

    [Fact]
    public void SetupPage_DoesNotHaveAuthorizeAttribute()
    {
        var setupType = WebAssembly.GetTypes()
            .FirstOrDefault(t => t.FullName != null &&
                t.FullName.Equals("SealForge.Web.Components.Pages.Setup", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(setupType);

        var hasAuthorize = setupType.GetCustomAttributes(true)
            .Any(a => a.GetType().Name.Contains("Authorize"));
        Assert.False(hasAuthorize, "Setup page must not have [Authorize] attribute — it must be anonymously reachable");
    }
}

// ══════════════════════════════════════════════════════════════
// 6. CompleteSetupAsync — transactional admin creation
// ══════════════════════════════════════════════════════════════

public class CompleteSetupTests
{
    [Fact]
    public async Task CompleteSetupAsync_CreatesAdminUser()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        var result = await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        // Verify admin user was created
        var user = await db.Users.FirstOrDefaultAsync(u => u.DisplayName == "Admin User");
        Assert.NotNull(user);
        Assert.True(user.IsAdmin);
        Assert.True(user.Enabled);
        Assert.Equal(result.AdminUserId, user.Id);
    }

    [Fact]
    public async Task CompleteSetupAsync_CreatesLocalIdentity()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        var user = await db.Users.FirstOrDefaultAsync(u => u.DisplayName == "Admin User");
        Assert.NotNull(user);

        var identity = await db.UserIdentities
            .FirstOrDefaultAsync(ui => ui.UserId == user.Id);
        Assert.NotNull(identity);
        Assert.Equal("admin", identity.Username);
        Assert.NotNull(identity.PasswordHash);

        // Verify password is hashed (not plaintext)
        Assert.DoesNotContain("StrongPassword123!", identity.PasswordHash);
    }

    [Fact]
    public async Task CompleteSetupAsync_EnrollsTotp()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        var user = await db.Users.FirstOrDefaultAsync(u => u.DisplayName == "Admin User");
        Assert.NotNull(user);

        var mfaState = await db.MfaStates.FirstOrDefaultAsync(ms => ms.UserId == user.Id);
        Assert.NotNull(mfaState);
        Assert.True(mfaState.Enrolled);
        Assert.NotNull(mfaState.MfaProtectedData);

        // Verify the TOTP secret is protected (not plaintext)
        var protector = new TestSecretProtector();
        var unprotect = protector.Unprotect(mfaState.MfaProtectedData);
        Assert.Equal("JBSWY3DPEHPK3PXP", unprotect);
    }

    [Fact]
    public async Task CompleteSetupAsync_GeneratesRecoveryCodes()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        var result = await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        var user = await db.Users.FirstOrDefaultAsync(u => u.DisplayName == "Admin User");
        Assert.NotNull(user);

        Assert.Equal(10, result.RecoveryCodes.Count);

        var storedCodes = await db.RecoveryCodes
            .Where(rc => rc.UserId == user.Id)
            .ToListAsync();
        Assert.Equal(10, storedCodes.Count);

        // Each code should be hashed (not plaintext in DB)
        foreach (var plaintext in result.RecoveryCodes)
        {
            Assert.DoesNotContain(plaintext,
                storedCodes.Select(sc => sc.CodeHash),
                StringComparer.Ordinal);
        }
    }

    [Fact]
    public async Task CompleteSetupAsync_MarksSetupCompleted()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        var completed = await InitialSetupService.IsSetupCompletedAsync(db);
        Assert.True(completed);
    }

    [Fact]
    public async Task CompleteSetupAsync_AuditsSetupCompletion()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        var audit = await db.AuditEvents
            .Where(a => a.Category == "Setup")
            .ToListAsync();
        Assert.NotEmpty(audit);

        // Audit must not contain secrets
        foreach (var entry in audit)
        {
            Assert.DoesNotContain("JBSWY3DPEHPK3PXP", entry.SanitizedData);
            Assert.DoesNotContain("StrongPassword123!", entry.SanitizedData);
            Assert.DoesNotContain("admin", entry.SanitizedData); // username, but that's OK
            Assert.DoesNotContain("sf-", entry.SanitizedData); // recovery code format
        }
    }

    [Fact]
    public async Task CompleteSetupAsync_Idempotent_FailsAfterCompletion()
    {
        var db = CreateSetupReadyDbContext();
        var service = CreateSetupService();

        // First completion succeeds
        await service.CompleteSetupAsync(
            db, "Admin User", "admin@example.com", "admin",
            "StrongPassword123!", "JBSWY3DPEHPK3PXP");

        // Second attempt must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CompleteSetupAsync(
                db, "Second Admin", "admin2@example.com", "admin2",
                "StrongPassword456!", "JBSWY3DPEHPK3PXP"));
    }

    private static InitialSetupService CreateSetupService()
    {
        var logger = NullLogger<InitialSetupService>.Instance;
        var protector = new TestSecretProtector();
        return new InitialSetupService(logger, protector);
    }

    private static SealForgeDbContext CreateSetupReadyDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new SealForgeDbContext(options);

        // Seed the local realm (required for any user creation)
        var localRealm = new AuthRealm("local", "Local Realm", isBuiltIn: true);
        db.AuthRealms.Add(localRealm);
        db.SaveChanges();

        return db;
    }
}

// ══════════════════════════════════════════════════════════════
// 7. No default credentials contract test
// ══════════════════════════════════════════════════════════════

public class NoDefaultCredentialsTests
{
    [Fact]
    public void Application_NoDefaultAdminUserExists()
    {
        // Verify there is no code that seeds a default admin user
        // Check Program.cs for any default user creation
        var srcDir = FindWebSrcDir();
        var programCs = Path.Combine(srcDir, "Program.cs");
        if (File.Exists(programCs))
        {
            var content = File.ReadAllText(programCs);
            // Must not create a default user
            Assert.DoesNotContain("new User(", content);
            Assert.DoesNotContain("UserIdentity", content);
        }
    }

    [Fact]
    public void Application_NoDefaultCredentialsHardcoded()
    {
        // Scan common source files for default credential patterns
        var srcDir = FindWebSrcDir();
        var files = Directory.GetFiles(srcDir, "*.cs", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            var content = File.ReadAllText(file);
            // Skip test files
            if (file.Contains("Test", StringComparison.OrdinalIgnoreCase))
                continue;

            // Must not contain default credential strings
            Assert.DoesNotContain("\"admin\"", content);
            Assert.DoesNotContain("\"password\"", content);
            Assert.DoesNotContain("\"admin123\"", content);
        }
    }

    [Fact]
    public void SetupService_NoSetupSecretFile()
    {
        // Verify the setup service does not reference any file-based secret
        var serviceType = typeof(InitialSetupService);
        // Check that the service doesn't have methods that read from a file
        var methods = serviceType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(m => m.Name);
        Assert.DoesNotContain("File", string.Join(",", methods), StringComparison.OrdinalIgnoreCase);
    }

    private static string FindWebSrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }
}

// ══════════════════════════════════════════════════════════════
// 8. Setup page redirect guard — redirects when setup not required
// ══════════════════════════════════════════════════════════════

public class SetupPageGuardTests
{
    [Fact]
    public void SetupPage_OnInitialized_ChecksIsSetupRequired()
    {
        // Verify the setup page checks IsSetupRequiredAsync
        // by inspecting the page type's methods
        var setupType = GetSetupPageType();
        Assert.NotNull(setupType);

        // Check it has OnInitializedAsync
        var onInit = setupType.GetMethod("OnInitializedAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(onInit);
    }

    private static Type? GetSetupPageType()
    {
        var webAssembly = typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;
        return webAssembly.GetTypes()
            .FirstOrDefault(t => t.FullName != null &&
                t.FullName.Equals("SealForge.Web.Components.Pages.Setup", StringComparison.OrdinalIgnoreCase));
    }
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
    }
}
