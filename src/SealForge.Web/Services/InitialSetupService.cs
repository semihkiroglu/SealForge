using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;

namespace SealForge.Web.Services;

/// <summary>
/// Manages the Initial Setup / bootstrap flow:
/// - Generates a high-entropy one-time setup code (kept hashed in memory).
/// - Validates the code with single-use and rate-limiting semantics.
/// - Completes setup by creating the first Local admin, enrolling TOTP,
///   generating recovery codes, and marking SetupCompleted.
/// </summary>
public class InitialSetupService
{
    private readonly ILogger<InitialSetupService> _logger;
    private readonly ISecretProtector _secretProtector;

    // In-memory state (volatile — regenerated on restart while setup is required)
    private string? _setupCodeHash;
    private DateTimeOffset _codeGeneratedAt = DateTimeOffset.MinValue;
    private readonly object _lock = new();

    // Rate-limiting: track attempts by client IP (in-memory)
    private readonly ConcurrentDictionary<string, RateLimitState> _attempts = new();

    private const int MaxAttemptsPerWindow = 5;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(1);
    private const int SetupCodeByteLength = 24; // 48 hex chars = ~192 bits entropy

    public InitialSetupService(
        ILogger<InitialSetupService> logger,
        ISecretProtector secretProtector)
    {
        _logger = logger;
        _secretProtector = secretProtector;
    }

    /// <summary>
    /// Generates a new high-entropy setup code, stores its hash in memory,
    /// and returns the plaintext code (to be printed once to Docker logs).
    /// </summary>
    public string GenerateAndLogSetupCode()
    {
        lock (_lock)
        {
            var plaintext = GenerateCryptoRandomString(SetupCodeByteLength);
            _setupCodeHash = HashCode(plaintext);
            _codeGeneratedAt = DateTimeOffset.UtcNow;

            Console.WriteLine();
            Console.WriteLine(new string('=', 64));
            Console.WriteLine("  SEALFORGE INITIAL SETUP CODE");
            Console.WriteLine(new string('=', 64));
            Console.WriteLine($"  Code: {plaintext}");
            Console.WriteLine("  Use this one-time code to complete first setup.");
            Console.WriteLine("  It is printed to stdout only and is not written to ILogger or audit.");
            Console.WriteLine(new string('=', 64));
            Console.WriteLine();

            _logger.LogWarning(
                "Initial setup code generated and printed to container stdout. Complete setup promptly.");

            return plaintext;
        }
    }

    /// <summary>
    /// Validates a setup code attempt. Returns true only if:
    /// - A code has been generated (setup is pending)
    /// - The hash matches
    /// - The code has not been used yet (single-use)
    /// - The caller has not exceeded the rate limit
    /// On successful validation, the stored hash is cleared (single-use consumed).
    /// </summary>
    public SetupCodeValidationResult ValidateAndConsumeSetupCode(string code, string clientIp)
    {
        if (string.IsNullOrWhiteSpace(code))
            return SetupCodeValidationResult.InvalidCode;

        // Rate-limit check
        if (!IsRateLimitAllowed(clientIp))
            return SetupCodeValidationResult.RateLimited;

        lock (_lock)
        {
            if (_setupCodeHash == null)
                return SetupCodeValidationResult.NoCodePending;

            var attemptedHash = HashCode(code);

            // Fixed-time comparison to prevent timing side-channel leakage.
            // Convert hex strings to byte spans for constant-time comparison.
            var storedBytes = Convert.FromHexString(_setupCodeHash);
            var attemptedBytes = Convert.FromHexString(attemptedHash);
            if (!CryptographicOperations.FixedTimeEquals(storedBytes, attemptedBytes))
            {
                RecordAttempt(clientIp);
                return SetupCodeValidationResult.InvalidCode;
            }

            // Single-use: consume the code
            _setupCodeHash = null;

            // Clear rate-limit state for this IP on success
            _attempts.TryRemove(clientIp, out _);

            _logger.LogInformation("Setup code validated and consumed successfully.");
            return SetupCodeValidationResult.Success;
        }
    }

    /// <summary>
    /// Indicates whether a setup code has been generated and is pending validation.
    /// Safe boolean — does not expose the plaintext code.
    /// </summary>
    public bool HasPendingSetupCode => _setupCodeHash != null;

    /// <summary>
    /// Returns the number of remaining attempts allowed for the given client IP
    /// within the current rate-limit window.
    /// </summary>
    public int GetRemainingAttempts(string clientIp)
    {
        if (string.IsNullOrWhiteSpace(clientIp))
            clientIp = "unknown";

        var now = DateTimeOffset.UtcNow;

        if (_attempts.TryGetValue(clientIp, out var state))
        {
            lock (state)
            {
                // Purge expired entries
                state.Attempts.RemoveAll(t => (now - t) > RateLimitWindow);
                return Math.Max(0, MaxAttemptsPerWindow - state.Attempts.Count);
            }
        }

        return MaxAttemptsPerWindow;
    }

    /// <summary>
    /// Returns the number of seconds to wait before the rate-limit window resets
    /// for the given client IP. Returns 0 if not currently rate-limited.
    /// </summary>
    public int GetRateLimitWaitSeconds(string clientIp)
    {
        if (string.IsNullOrWhiteSpace(clientIp))
            clientIp = "unknown";

        var now = DateTimeOffset.UtcNow;

        if (_attempts.TryGetValue(clientIp, out var state))
        {
            lock (state)
            {
                // Purge expired entries first
                state.Attempts.RemoveAll(t => (now - t) > RateLimitWindow);

                if (state.Attempts.Count >= MaxAttemptsPerWindow && state.Attempts.Count > 0)
                {
                    var oldest = state.Attempts.Min();
                    var elapsed = now - oldest;
                    var remaining = RateLimitWindow - elapsed;
                    if (remaining > TimeSpan.Zero)
                        return (int)Math.Ceiling(remaining.TotalSeconds);
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// Checks whether setup has already been completed by looking up
    /// the RuntimeConfiguration key "SetupCompleted".
    /// </summary>
    public static async Task<bool> IsSetupCompletedAsync(SealForgeDbContext db)
    {
        var config = await db.RuntimeConfigurations
            .FirstOrDefaultAsync(rc => rc.Key == "SetupCompleted");
        return string.Equals(config?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks whether at least one interactive (Local) admin user exists.
    /// </summary>
    public static async Task<bool> HasInteractiveAdminAsync(SealForgeDbContext db)
    {
        var localRealm = await db.AuthRealms
            .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name.ToLower() == AuthRealm.LocalRealmName);
        if (localRealm == null)
            return false;

        return await db.Users
            .AnyAsync(u => u.IsAdmin && u.Enabled &&
                db.UserIdentities.Any(ui =>
                    ui.UserId == u.Id &&
                    ui.AuthRealmId == localRealm.Id));
    }

    /// <summary>
    /// Determines whether Initial Setup is required:
    /// SetupCompleted != true AND no interactive admin exists.
    /// </summary>
    public static async Task<bool> IsSetupRequiredAsync(SealForgeDbContext db)
    {
        return !await IsSetupCompletedAsync(db) && !await HasInteractiveAdminAsync(db);
    }

    /// <summary>
    /// Completes the setup flow transactionally:
    /// 1. Creates the first Local admin user with the given credentials.
    /// 2. Enrolls TOTP.
    /// 3. Generates recovery codes.
    /// 4. Marks SetupCompleted = true in RuntimeConfiguration.
    /// Returns the plaintext recovery codes so they can be shown to the admin once.
    /// </summary>
    public async Task<SetupCompletionResult> CompleteSetupAsync(
        SealForgeDbContext db,
        string displayName,
        string email,
        string username,
        string password,
        string totpSecretBase32)
    {
        // Ensure the local realm exists
        var localRealm = await db.AuthRealms
                           .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name.ToLower() == AuthRealm.LocalRealmName)
                       ?? throw new InvalidOperationException("Local auth realm not found — has the database been initialized?");

        // Require a transaction for atomicity on production databases.
        // InMemory provider (tests only) does not support transactions — proceed with warning.
        var providerName = db.Database.ProviderName ?? "";
        var isInMemory = providerName.Contains("InMemory", StringComparison.OrdinalIgnoreCase);

        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;

        if (!isInMemory)
        {
            transaction = await db.Database.BeginTransactionAsync();
        }
        else
        {
            _logger.LogWarning(
                "InMemory database provider detected — proceeding without a transaction. Not suitable for production use.");
        }

        try
        {
            // Re-check setup status for concurrency safety (under transaction if available)
            var existingCompleted = await db.RuntimeConfigurations
                .FirstOrDefaultAsync(rc => rc.Key == "SetupCompleted");
            if (existingCompleted?.Value == "true")
            {
                throw new InvalidOperationException("Setup has already been completed.");
            }

            // Re-check admin existence under transaction
            var hasAdmin = await db.Users
                .AnyAsync(u => u.IsAdmin && u.Enabled &&
                    db.UserIdentities.Any(ui =>
                        ui.UserId == u.Id &&
                        ui.AuthRealmId == localRealm.Id));
            if (hasAdmin)
            {
                // Distinguish between normal re-entry and partial-complete scenario
                if (existingCompleted?.Value != "true")
                {
                    throw new InvalidOperationException(
                        "Setup appears partially complete. An admin account already exists but setup was not finalized. " +
                        "You may try logging in with the credentials you provided. " +
                        "If you cannot log in, reset the database and restart the setup process.");
                }
                throw new InvalidOperationException("An interactive admin already exists — setup is not available.");
            }

            // ---- Build all entities first, then save atomically in a single batch ----
            // EF Core orders INSERTs correctly based on FK relationships.

            // 1. Create the admin user
            var user = new User(displayName, email, isAdmin: true);
            db.Users.Add(user);

            var hasher = new PasswordHasher<User>();
            var passwordHash = hasher.HashPassword(user, password);
            var identity = new UserIdentity(username, localRealm, passwordHash);
            user.AddIdentity(identity);
            db.UserIdentities.Add(identity);

            // 2. Enroll TOTP
            var mfaState = new MfaState(user.Id);
            var protectedSecret = _secretProtector.Protect(totpSecretBase32);
            mfaState.SetProtectedTotpData(protectedSecret);
            mfaState.MarkEnrolled();
            db.MfaStates.Add(mfaState);

            // 3. Generate 10 recovery codes
            var passwordHasher = new PasswordHasher<User>();
            var recoveryCodePlaintexts = new List<string>();
            var recoveryCodes = new List<RecoveryCode>();

            for (int i = 0; i < 10; i++)
            {
                var plaintext = GenerateRecoveryCode();
                recoveryCodePlaintexts.Add(plaintext);
                var codeHash = passwordHasher.HashPassword(user, plaintext);
                var rc = new RecoveryCode(user.Id, codeHash);
                recoveryCodes.Add(rc);
            }
            db.RecoveryCodes.AddRange(recoveryCodes);

            // 4. Mark SetupCompleted
            if (existingCompleted == null)
            {
                var setupCompletedConfig = new RuntimeConfiguration(
                    "SetupCompleted", "true",
                    "Indicates whether the initial setup flow has been completed.");
                db.RuntimeConfigurations.Add(setupCompletedConfig);
            }
            else
            {
                // Should not happen after our check, but handle idempotently.
                existingCompleted.SetValue("true");
            }

            // 5. Audit setup completion (no secrets/codes in audit)
            var auditEvent = new AuditEvent("Setup", "Initial setup completed. Admin user created, TOTP enrolled, recovery codes generated.");
            db.AuditEvents.Add(auditEvent);

            // ---- Single atomic save: all entities written in one batch ----
            await db.SaveChangesAsync();

            if (transaction != null)
                await transaction.CommitAsync();

            // Clear in-memory setup code state
            lock (_lock)
            {
                _setupCodeHash = null;
            }

            _logger.LogInformation("Initial setup completed successfully by user {UserId}.", user.Id);

            return new SetupCompletionResult(user.Id, recoveryCodePlaintexts);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync();
            throw;
        }
        finally
        {
            if (transaction != null)
                await transaction.DisposeAsync();
        }
    }

    private static string GenerateCryptoRandomString(int byteLength)
    {
        var bytes = new byte[byteLength];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string GenerateRecoveryCode()
    {
        var bytes = new byte[8]; // 16 hex chars = 64 bits per code
        RandomNumberGenerator.Fill(bytes);
        // Format: sf-XXXX-XXXX
        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"sf-{hex[..4]}-{hex[4..]}";
    }

    /// <summary>
    /// Produces a hex-encoded SHA-256 hash for in-memory, single-use setup code
    /// comparison. The hash is never persisted; the plaintext code is regenerated
    /// on every restart. Rate limiting (5/min/IP) and ~192-bit entropy (24 random
    /// bytes) provide adequate brute-force protection for this ephemeral use case.
    /// Persisted password hashes use <see cref="PasswordHasher{TUser}"/>.
    /// </summary>
    private static string HashCode(string code)
    {
        var bytes = Encoding.UTF8.GetBytes(code);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private bool IsRateLimitAllowed(string clientIp)
    {
        if (string.IsNullOrWhiteSpace(clientIp))
            clientIp = "unknown";

        var now = DateTimeOffset.UtcNow;

        var state = _attempts.GetOrAdd(clientIp, _ => new RateLimitState());

        lock (state)
        {
            // Purge expired entries
            state.Attempts.RemoveAll(t => (now - t) > RateLimitWindow);

            if (state.Attempts.Count >= MaxAttemptsPerWindow)
            {
                _logger.LogWarning("Rate limit exceeded for setup code attempts from IP {ClientIp}", clientIp);
                return false;
            }

            return true;
        }
    }

    private void RecordAttempt(string clientIp)
    {
        if (string.IsNullOrWhiteSpace(clientIp))
            clientIp = "unknown";

        var state = _attempts.GetOrAdd(clientIp, _ => new RateLimitState());

        lock (state)
        {
            state.Attempts.Add(DateTimeOffset.UtcNow);
        }
    }

    private class RateLimitState
    {
        public List<DateTimeOffset> Attempts { get; } = new();
    }
}

/// <summary>
/// Result of a successful setup completion.
/// </summary>
public record SetupCompletionResult(Guid AdminUserId, List<string> RecoveryCodes);

/// <summary>
/// Result of a setup code validation attempt.
/// </summary>
public enum SetupCodeValidationResult
{
    /// <summary>The setup code was valid and has been consumed (single-use).</summary>
    Success,
    /// <summary>The provided code does not match the generated setup code.</summary>
    InvalidCode,
    /// <summary>Too many invalid attempts; rate-limited.</summary>
    RateLimited,
    /// <summary>No setup code is pending (setup already completed or not yet generated).</summary>
    NoCodePending
}
