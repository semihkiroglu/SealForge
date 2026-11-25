using SealForge.Application.Interfaces;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Web.Auth;

/// <summary>
/// Result of generating a password reset code.
/// </summary>
public record GenerateResetCodeResult(string PlaintextCode, PasswordResetCode Code);

/// <summary>
/// Result of consuming a password reset code.
/// </summary>
public record ConsumeResetCodeResult(bool Success, string? FailureReason);

/// <summary>
/// Admin-assisted password reset / activation code flow.
/// Admins generate high-entropy, single-use, short-lived codes for local users.
/// Users consume the code on a public page to set or reset their password.
/// Only the code hash is stored; plaintext is shown once to the admin.
/// </summary>
public class AdminPasswordResetService
{
    private readonly SealForgeDbContext _db;
    private readonly PasswordHasher<User> _passwordHasher;
    private readonly IAuditService _auditService;

    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30);
    private const int CodeByteLength = 32; // 256 bits -> hex string of 64 chars

    public AdminPasswordResetService(SealForgeDbContext db, IAuditService auditService)
    {
        _db = db;
        _passwordHasher = new PasswordHasher<User>();
        _auditService = auditService;
    }

    /// <summary>
    /// Generates a high-entropy, single-use reset code for the target user.
    /// Returns the plaintext code (shown once to the admin) and the stored entity.
    /// Throws if the target user has no local identity in the built-in realm.
    /// </summary>
    public async Task<GenerateResetCodeResult> GenerateResetCodeAsync(
        Guid adminUserId,
        Guid targetUserId,
        string? purpose = null)
    {
        // Verify admin exists
        var admin = await _db.Users.FindAsync(adminUserId);
        if (admin == null || admin.DeletedAt.HasValue)
            throw new InvalidOperationException("Admin user not found");

        // Verify target user exists and has a local identity
        var targetUser = await _db.Users.FindAsync(targetUserId);
        if (targetUser == null || targetUser.DeletedAt.HasValue)
            throw new InvalidOperationException("Target user not found");

        // Check for local identity
        var localRealm = await _db.AuthRealms
            .FirstOrDefaultAsync(r => r.ProviderType == AuthRealmProviderType.Local);
        if (localRealm == null)
            throw new InvalidOperationException("Local authentication realm not configured");

        var localIdentity = await _db.UserIdentities
            .FirstOrDefaultAsync(ui =>
                ui.UserId == targetUserId &&
                ui.DeletedAt == null &&
                ui.AuthRealmId == localRealm.Id);

        if (localIdentity == null)
            throw new InvalidOperationException("Target user has no local identity — cannot generate password reset code");

        // Generate high-entropy code
        var bytes = new byte[CodeByteLength];
        RandomNumberGenerator.Fill(bytes);
        var plaintextCode = Convert.ToHexString(bytes).ToLowerInvariant();

        // Hash the code using PasswordHasher (same as recovery codes)
        var codeHash = _passwordHasher.HashPassword(targetUser, plaintextCode);

        var resetCode = new PasswordResetCode(
            targetUserId,
            codeHash,
            adminUserId,
            CodeLifetime,
            purpose);

        _db.PasswordResetCodes.Add(resetCode);
        await _db.SaveChangesAsync();

        await _auditService.RecordAuditAsync(new AuditRecord(
            "AdminPasswordReset",
            AuditEventTypes.PasswordResetCodeGenerated,
            AuditOutcomes.Success,
            "Admin",
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["TargetUserId"] = targetUserId,
                ["Purpose"] = purpose ?? "password_reset"
            }),
            CancellationToken.None);

        return new GenerateResetCodeResult(plaintextCode, resetCode);
    }

    /// <summary>
    /// Validates and consumes a password reset code.
    /// On success: updates password hash, rotates security stamp, marks code used.
    /// </summary>
    public async Task<ConsumeResetCodeResult> ConsumeResetCodeAsync(
        string code,
        string newPassword,
        string? clientIp = null)
    {
        // Basic validation
        if (string.IsNullOrWhiteSpace(code))
            return new ConsumeResetCodeResult(false, "Reset code is required");

        if (string.IsNullOrWhiteSpace(newPassword))
            return new ConsumeResetCodeResult(false, "New password is required");

        var passwordError = PasswordPolicy.ValidateNewPassword(newPassword);
        if (passwordError is not null)
            return new ConsumeResetCodeResult(false, passwordError);

        // Find all valid (not used, not expired) codes
        var now = DateTimeOffset.UtcNow;
        var validCodes = await _db.PasswordResetCodes
            .Where(c => c.UsedAt == null && c.ExpiresAt > now)
            .ToListAsync();

        if (validCodes.Count == 0)
            return new ConsumeResetCodeResult(false, "No valid reset codes found — code may have expired or already been used");

        // Find matching code by hash verification
        PasswordResetCode? matchedCode = null;
        User? targetUser = null;

        foreach (var candidate in validCodes)
        {
            // We need the user to verify the hash (PasswordHasher is per-user)
            var user = await _db.Users.FindAsync(candidate.UserId);
            if (user == null || user.DeletedAt.HasValue) continue;

            var result = _passwordHasher.VerifyHashedPassword(user, candidate.CodeHash, code);
            if (result != PasswordVerificationResult.Failed)
            {
                matchedCode = candidate;
                targetUser = user;
                break;
            }
        }

        if (matchedCode == null || targetUser == null)
            return new ConsumeResetCodeResult(false, "Invalid or expired reset code");

        // Check expiration again defensively
        if (matchedCode.IsExpired)
            return new ConsumeResetCodeResult(false, "Reset code has expired");

        // Check if already used (should not happen since we filtered, but be safe)
        if (matchedCode.IsUsed)
            return new ConsumeResetCodeResult(false, "Reset code has already been used");

        // Find the local identity for this user
        var localRealm = await _db.AuthRealms
            .FirstOrDefaultAsync(r => r.ProviderType == AuthRealmProviderType.Local);
        if (localRealm == null)
            return new ConsumeResetCodeResult(false, "Local authentication realm not configured");

        var identity = await _db.UserIdentities
            .FirstOrDefaultAsync(ui =>
                ui.UserId == targetUser.Id &&
                ui.DeletedAt == null &&
                ui.AuthRealmId == localRealm.Id);

        if (identity == null)
            return new ConsumeResetCodeResult(false, "Target user has no local identity — password cannot be set");

        // Execute the password update atomically
        // Set new password hash
        var newHash = _passwordHasher.HashPassword(targetUser, newPassword);
        await UpdatePasswordHashAsync(identity, newHash, targetUser, matchedCode);

        return new ConsumeResetCodeResult(true, null);
    }

    /// <summary>
    /// Permanently sets a new password hash for a user identity, consuming the
    /// reset code and rotating the security stamp in a single transaction.
    /// </summary>
    private async Task UpdatePasswordHashAsync(
        UserIdentity identity,
        string newPasswordHash,
        User targetUser,
        PasswordResetCode resetCode)
    {
        identity.ChangePasswordHash(newPasswordHash);

        // Consume the code
        resetCode.MarkUsed();

        // Rotate security stamp to invalidate all existing sessions
        targetUser.RotateSecurityStamp();

        // Audit — no plaintext stored
        var auditEvent = new AuditEvent(
            "PasswordReset",
            $"Password reset via admin-generated code for user {targetUser.Id}");
        _db.AuditEvents.Add(auditEvent);

        await _db.SaveChangesAsync();
    }
}
