using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Auth;

/// <summary>
/// Command-mode handler for the "recover-admin" CLI argument.
/// Invoked as:
///   dotnet SealForge.Web.dll recover-admin --user admin@example.com
///
/// Without --user, auto-selects a single local admin if exactly one exists;
/// if zero or multiple, prints an error with the list and exits.
///
/// Generates a one-time password reset code, marks MFA reset required,
/// deletes existing recovery codes, rotates the security stamp, and
/// prints the code to console/logs. No plaintext is stored in the DB.
/// </summary>
public static class AdminRecoveryCommand
{
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;

    /// <summary>
    /// Runs the admin recovery command. Returns 0 on success, 1 on failure.
    /// </summary>
    public static async Task<int> RunAsync(
        string[] args,
        IServiceProvider serviceProvider,
        ILogger logger)
    {
        try
        {
            using var scope = serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var passwordResetService = scope.ServiceProvider
                .GetRequiredService<AdminPasswordResetService>();

            // ── Parse --user identifier ────────────────────────────
            var targetIdentifier = ParseTargetIdentifier(args);

            // ── Resolve target admin ────────────────────────────────
            User? targetAdmin = null;

            if (targetIdentifier != null)
            {
                // Try lookup by email first
                targetAdmin = await db.Users
                    .FirstOrDefaultAsync(u =>
                        u.Email == targetIdentifier &&
                        u.IsAdmin &&
                        u.Enabled);

                // Fall back to username lookup via identity
                if (targetAdmin == null)
                {
                    var localRealm = await db.AuthRealms
                        .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name == "local");

                    if (localRealm != null)
                    {
                        targetAdmin = await db.Users
                            .FirstOrDefaultAsync(u =>
                                u.IsAdmin &&
                                u.Enabled &&
                                db.UserIdentities.Any(ui =>
                                    ui.UserId == u.Id &&
                                    ui.AuthRealmId == localRealm.Id &&
                                    ui.Username == targetIdentifier));
                    }
                }

                if (targetAdmin == null)
                {
                    logger.LogError(
                        "No enabled admin found matching identifier '{Identifier}'.",
                        targetIdentifier);
                    Console.Error.WriteLine(
                        $"ERROR: No enabled admin found matching '{targetIdentifier}'.");
                    return ExitFailure;
                }
            }
            else
            {
                // No target specified — auto-select or error
                var localRealm = await db.AuthRealms
                    .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name == "local");

                if (localRealm == null)
                {
                    logger.LogError("Local authentication realm not found.");
                    Console.Error.WriteLine(
                        "ERROR: Local authentication realm not found — has the database been initialized?");
                    return ExitFailure;
                }

                var admins = await db.Users
                    .Where(u => u.IsAdmin && u.Enabled &&
                        db.UserIdentities.Any(ui =>
                            ui.UserId == u.Id &&
                            ui.AuthRealmId == localRealm.Id))
                    .ToListAsync();

                if (admins.Count == 0)
                {
                    logger.LogError(
                        "No enabled local admin users found. Use --user to specify a target.");
                    Console.Error.WriteLine(
                        "ERROR: No enabled local admin users found. Use --user <email> to specify a target.");
                    return ExitFailure;
                }

                if (admins.Count > 1)
                {
                    var adminList = string.Join(
                        ", ",
                        admins.Select(a => $"'{a.Email}' (id: {a.Id})"));
                    logger.LogError(
                        "Multiple enabled local admins found ({Count}). Use --user <email> to specify one. Found: {List}",
                        admins.Count,
                        adminList);
                    Console.Error.WriteLine(
                        $"ERROR: Multiple enabled local admins found ({admins.Count}). Specify one with --user <email>.");
                    foreach (var a in admins)
                    {
                        Console.Error.WriteLine(
                            $"  - {a.Email} (display name: {a.DisplayName})");
                    }
                    return ExitFailure;
                }

                targetAdmin = admins[0];
            }

            // ── Verify local identity exists ───────────────────────
            var locateLocalRealm = await db.AuthRealms
                .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name == "local");

            if (locateLocalRealm == null)
            {
                logger.LogError("Local authentication realm not found.");
                Console.Error.WriteLine(
                    "ERROR: Local authentication realm not found.");
                return ExitFailure;
            }

            var localIdentity = await db.UserIdentities
                .FirstOrDefaultAsync(ui =>
                    ui.UserId == targetAdmin.Id &&
                    ui.AuthRealmId == locateLocalRealm.Id);

            if (localIdentity == null)
            {
                logger.LogError(
                    "Admin '{Email}' has no local identity — cannot generate password reset code.",
                    targetAdmin.Email);
                Console.Error.WriteLine(
                    $"ERROR: Admin '{targetAdmin.Email}' has no local identity and cannot use password reset.");
                return ExitFailure;
            }

            // ── Generate password reset code (self-reset) ──────────
            var codeResult = await passwordResetService.GenerateResetCodeAsync(
                adminUserId: targetAdmin.Id,
                targetUserId: targetAdmin.Id,
                purpose: "admin-recovery");

            // ── Mark MFA reset required and clear recovery codes ──
            var mfaState = await db.MfaStates
                .FirstOrDefaultAsync(m => m.UserId == targetAdmin.Id);

            if (mfaState != null)
            {
                mfaState.MarkResetRequired();

                // Delete all unused recovery codes for this admin
                var recoveryCodes = await db.RecoveryCodes
                    .Where(rc => rc.UserId == targetAdmin.Id && rc.UsedAt == null)
                    .ToListAsync();
                db.RecoveryCodes.RemoveRange(recoveryCodes);

                logger.LogInformation(
                    "MFA reset required and {Count} unused recovery code(s) cleared for admin '{Email}'.",
                    recoveryCodes.Count,
                    targetAdmin.Email);
            }
            else
            {
                logger.LogInformation(
                    "No MFA state found for admin '{Email}' — MFA reset skipped.",
                    targetAdmin.Email);
            }

            // ── Rotate security stamp to invalidate existing sessions ──
            targetAdmin.RotateSecurityStamp();

            // ── Audit event (no plaintext code) ──────────────────────
            var auditEvent = new AuditEvent(
                "AdminRecovery",
                $"Admin recovery initiated for user {targetAdmin.Id} ({targetAdmin.Email})");
            db.AuditEvents.Add(auditEvent);

            await db.SaveChangesAsync();

            // ── Output the code to console and logs ──────────────────
            const int codeValidityMinutes = 30;

            logger.LogWarning("=== ADMIN RECOVERY CODE ===");
            logger.LogWarning("=== {AdminRecoveryCode} ===", codeResult.PlaintextCode);
            logger.LogWarning(
                "=== Valid for {Minutes} minutes. Use it at the password reset page to set a new password. ===",
                codeValidityMinutes);
            logger.LogWarning(
                "=== MFA has been reset. After password reset, the admin must re-enroll MFA. ===");

            Console.WriteLine();
            Console.WriteLine(new string('=', 60));
            Console.WriteLine("  ADMIN RECOVERY CODE");
            Console.WriteLine(new string('=', 60));
            Console.WriteLine($"  Code:   {codeResult.PlaintextCode}");
            Console.WriteLine($"  User:   {targetAdmin.Email}");
            Console.WriteLine($"  Valid:  {codeValidityMinutes} minutes");
            Console.WriteLine();
            Console.WriteLine(
                "  Use this code at the password reset page to set a new password.");
            Console.WriteLine(
                "  MFA enrollment has been reset — re-enrollment will be required");
            Console.WriteLine("  after password reset.");
            Console.WriteLine(new string('=', 60));
            Console.WriteLine();

            logger.LogInformation(
                "Admin recovery completed successfully for '{Email}' (user id: {UserId}).",
                targetAdmin.Email,
                targetAdmin.Id);

            return ExitSuccess;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Admin recovery command failed: {Message}", ex.Message);
            Console.Error.WriteLine($"ERROR: Admin recovery failed — {ex.Message}");
            return ExitFailure;
        }
    }

    /// <summary>
    /// Parses the target user identifier from --user, --username, or --email arguments.
    /// Returns null if not provided.
    /// </summary>
    private static string? ParseTargetIdentifier(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            var arg = args[i].Trim().ToLowerInvariant();
            if (arg is "--user" or "--username" or "--email")
            {
                var value = args[i + 1].Trim();
                if (!string.IsNullOrWhiteSpace(value) && !value.StartsWith("--"))
                {
                    return value;
                }
            }
        }
        return null;
    }
}
