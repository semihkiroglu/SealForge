using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;

namespace SealForge.Web.Auth;

/// <summary>
/// Result of an interactive login attempt.
/// </summary>
public record InteractiveLoginResult(bool Success, string? FailureReason, ClaimsPrincipal? Principal);

/// <summary>
/// Result of a passkey (FIDO2) assertion attempt. **Future capability — NOT available in V1.0.0.**
/// V1 MFA is TOTP-only per user decision. This type is a stub to ensure the contract
/// surface compiles; it always fails closed.
/// </summary>
public record PasskeyAssertionResult(bool Success, string? FailureReason);

/// <summary>
/// V1 interactive login service providing password+TOTP authentication
/// and recovery code handling.
///
/// Passkey/FIDO2 is a **future capability only** — V1 MFA is exclusively TOTP
/// per user decision. The <see cref="PasskeyAssertionResult"/> type and
/// <see cref="AssertPasskey"/> method are contract surface stubs that always
/// fail closed; they are NOT usable in V1.0.0.
///
/// Password hashing uses ASP.NET Core <see cref="PasswordHasher{TUser}"/>.
/// TOTP secrets are stored encrypted at rest via <see cref="ISecretProtector"/>.
/// Recovery codes are hashed and stored in the <see cref="RecoveryCode"/> table.
///
/// All login outcomes (success, failure, TOTP failure, denied) are audited via
/// <see cref="IAuditService"/> with secret-free metadata.
/// </summary>
public class InteractiveLoginService
{
    private readonly SealForgeDbContext _db;
    private readonly PasswordHasher<User> _passwordHasher;
    private readonly IInteractiveMfaPolicy _mfaPolicy;
    private readonly ISecretProtector _secretProtector;
    private readonly ILogger<InteractiveLoginService> _logger;
    private readonly IAuditService _auditService;

    public InteractiveLoginService(
        SealForgeDbContext db,
        IInteractiveMfaPolicy mfaPolicy,
        ISecretProtector secretProtector,
        ILogger<InteractiveLoginService> logger,
        IAuditService auditService)
    {
        _db = db;
        _passwordHasher = new PasswordHasher<User>();
        _mfaPolicy = mfaPolicy;
        _secretProtector = secretProtector;
        _logger = logger;
        _auditService = auditService;
    }

    /// <summary>
    /// Attempts password+TOTP login for a user in the Local realm.
    /// Returns a <see cref="ClaimsPrincipal"/> on success that includes
    /// the admin claim and MFA claim only if the user is an admin with valid TOTP.
    ///
    /// TOTP is mandatory for all interactive users per V1 policy.
    /// A user without enrolled MFA cannot proceed with interactive login.
    /// </summary>
    public async Task<InteractiveLoginResult> LoginWithPasswordAsync(
        string username,
        string password,
        string? totpCode = null)
    {
        // Find the user by username in the Local (built-in) realm
        var localRealm = await _db.AuthRealms
            .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name == "local");

        if (localRealm == null)
        {
            return Failure("Local authentication realm not configured");
        }

        var identity = await _db.UserIdentities
            .Include(ui => ui.AuthRealm)
            .FirstOrDefaultAsync(ui =>
                ui.AuthRealmId == localRealm.Id &&
                ui.Username == username &&
                ui.Enabled);

        if (identity == null)
        {
            await AuditLoginFailure(null, "UserNotFoundOrDisabled", "Invalid username or password");
            return Failure("Invalid username or password");
        }

        // Validate password hash using ASP.NET Core PasswordHasher
        if (string.IsNullOrEmpty(identity.PasswordHash))
        {
            await AuditLoginFailure(identity.UserId, "NoPasswordHash", "Invalid username or password");
            return Failure("Invalid username or password");
        }

        var user = await _db.Users.FindAsync(identity.UserId);
        if (user == null || !user.Enabled)
        {
            await AuditLoginFailure(identity.UserId, "UserDisabled", "User account is disabled");
            return Failure("User account is disabled");
        }

        var passwordResult = _passwordHasher.VerifyHashedPassword(user, identity.PasswordHash, password);
        if (passwordResult == PasswordVerificationResult.Failed)
        {
            await AuditLoginFailure(user.Id, "InvalidPassword", "Invalid username or password");
            return Failure("Invalid username or password");
        }

        // Load MFA state
        var mfaState = await _db.MfaStates
            .FirstOrDefaultAsync(ms => ms.UserId == user.Id);

        // Check MFA policy — TOTP is mandatory
        if (mfaState != null)
        {
            var mfaResult = _mfaPolicy.CanProceed(mfaState);
            if (!mfaResult.Allowed)
            {
                await AuditTotpFailure(user.Id, "MfaPolicyDenied", mfaResult.Reason);
                return Failure(mfaResult.Reason);
            }

            // If MFA is enrolled, validate TOTP code
            if (mfaState.Enrolled)
            {
                if (string.IsNullOrWhiteSpace(totpCode))
                {
                    await AuditTotpFailure(user.Id, "TotpMissing", "TOTP code is required");
                    return Failure("TOTP code is required");
                }

                if (!ValidateTotpCode(mfaState, totpCode))
                {
                    await AuditTotpFailure(user.Id, "InvalidTotp", "Invalid TOTP code");
                    return Failure("Invalid TOTP code");
                }
            }
            else
            {
                // MfaState exists but not enrolled — user needs to enroll
                // Allow limited session (no MFA claim) for enrollment flow
            }
        }
        else
        {
            // No MfaState record — user hasn't enrolled MFA
            // Allow limited session for enrollment flow
        }

        // Build claims
        var isMfaEnrolledAndValid = mfaState?.Enrolled == true;
        var now = DateTimeOffset.UtcNow;

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(AuthConstants.AdminUserIdClaim, user.Id.ToString()),
            new(AuthConstants.DisplayNameClaim, user.DisplayName),
            new(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive),
            new(ClaimTypes.Role, "InteractiveUser"),
            // Security stamp for session revocation validation
            new(AuthConstants.SecurityStampClaim, user.SecurityStamp),
            // Session lifecycle claims for absolute lifetime and idle timeout
            new(AuthConstants.SessionCreatedAtClaim, now.ToString("O")),
            new(AuthConstants.LastActivityAtClaim, now.ToString("O")),
        };

        // Only add MFA claims if TOTP was validated
        if (isMfaEnrolledAndValid)
        {
            claims.Add(new(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue));
            claims.Add(new(AuthConstants.MfaVerifiedAtClaim, now.ToString("O")));
        }

        // Only add admin role claim if the user is an admin AND MFA is authenticated
        if (user.IsAdmin && isMfaEnrolledAndValid)
        {
            claims.Add(new(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue));
        }

        var identity_ = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity_);

        await _auditService.RecordAuditAsync(new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.InteractiveLoginSuccess,
            AuditOutcomes.Success,
            "User",
            ActorUserId: user.Id,
            Metadata: new Dictionary<string, object?>
            {
                ["MfaEnrolled"] = isMfaEnrolledAndValid,
                ["IsAdmin"] = user.IsAdmin
            }),
            CancellationToken.None);

        _logger.LogInformation(
            "Interactive login success for user {UserId} (Admin: {IsAdmin}, MFA: {MfaEnrolled})",
            user.Id, user.IsAdmin, isMfaEnrolledAndValid);

        return new InteractiveLoginResult(true, null, principal);
    }

    /// <summary>
    /// Handles recovery code usage. When a recovery code is used, MFA re-enrollment
    /// is required per V1 policy. This method validates the recovery code hash
    /// against stored hashed recovery codes and marks it used.
    /// Returns the login principal (without MFA claim) so the user can access
    /// the re-enrollment page only.
    /// </summary>
    public async Task<InteractiveLoginResult> LoginWithRecoveryCodeAsync(
        string username,
        string recoveryCode)
    {
        var localRealm = await _db.AuthRealms
            .FirstOrDefaultAsync(r => r.IsBuiltIn && r.Name == "local");

        if (localRealm == null)
        {
            return Failure("Local authentication realm not configured");
        }

        var identity = await _db.UserIdentities
            .Include(ui => ui.AuthRealm)
            .FirstOrDefaultAsync(ui =>
                ui.AuthRealmId == localRealm.Id &&
                ui.Username == username &&
                ui.Enabled);

        if (identity == null)
        {
            return Failure("Invalid username or recovery code");
        }

        var user = await _db.Users.FindAsync(identity.UserId);
        if (user == null || !user.Enabled)
        {
            await _auditService.RecordAuditAsync(new AuditRecord(
                "InteractiveLogin",
                AuditEventTypes.InteractiveLoginRecoveryCodeFailure,
                AuditOutcomes.Failure,
                "User",
                ActorUserId: user?.Id,
                Metadata: new Dictionary<string, object?>
                {
                    ["Reason"] = "UserDisabled"
                }),
                CancellationToken.None);
            return Failure("User account is disabled");
        }

        if (string.IsNullOrWhiteSpace(recoveryCode))
        {
            await _auditService.RecordAuditAsync(new AuditRecord(
                "InteractiveLogin",
                AuditEventTypes.InteractiveLoginRecoveryCodeFailure,
                AuditOutcomes.Failure,
                "User",
                ActorUserId: user.Id,
                Metadata: new Dictionary<string, object?>
                {
                    ["Reason"] = "RecoveryCodeMissing"
                }),
                CancellationToken.None);
            return Failure("Recovery code is required");
        }

        // Find unused recovery codes for this user
        var storedCodes = await _db.RecoveryCodes
            .Where(rc => rc.UserId == user.Id && rc.UsedAt == null)
            .ToListAsync();

        if (storedCodes.Count == 0)
        {
            await _auditService.RecordAuditAsync(new AuditRecord(
                "InteractiveLogin",
                AuditEventTypes.InteractiveLoginRecoveryCodeFailure,
                AuditOutcomes.Failure,
                "User",
                ActorUserId: user.Id,
                Metadata: new Dictionary<string, object?>
                {
                    ["Reason"] = "NoValidRecoveryCodes"
                }),
                CancellationToken.None);
            return Failure("No valid recovery codes available — contact an administrator");
        }

        // Validate the recovery code against stored hashes
        RecoveryCode? matchedCode = null;
        foreach (var storedCode in storedCodes)
        {
            var result = _passwordHasher.VerifyHashedPassword(user, storedCode.CodeHash, recoveryCode);
            if (result != PasswordVerificationResult.Failed)
            {
                matchedCode = storedCode;
                break;
            }
        }

        if (matchedCode == null)
        {
            _logger.LogWarning("Invalid recovery code attempt for user {UserId}", user.Id);
            await _auditService.RecordAuditAsync(new AuditRecord(
                "InteractiveLogin",
                AuditEventTypes.InteractiveLoginRecoveryCodeFailure,
                AuditOutcomes.Failure,
                "User",
                ActorUserId: user.Id,
                Metadata: new Dictionary<string, object?>
                {
                    ["Reason"] = "InvalidRecoveryCode"
                }),
                CancellationToken.None);
            return Failure("Invalid recovery code");
        }

        // Mark the recovery code as used
        matchedCode.MarkUsed();

        // Mark MFA re-enrollment as required
        var mfaState = await _db.MfaStates
            .FirstOrDefaultAsync(ms => ms.UserId == user.Id);

        if (mfaState == null)
        {
            mfaState = new MfaState(user.Id);
            _db.MfaStates.Add(mfaState);
        }

        mfaState.MarkRecoveryCodeReenrollRequired();

        // Build limited claims — no MFA claim, no admin
        var now = DateTimeOffset.UtcNow;
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(AuthConstants.AdminUserIdClaim, user.Id.ToString()),
            new(AuthConstants.DisplayNameClaim, user.DisplayName),
            new(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive),
            new(ClaimTypes.Role, "InteractiveUser"),
            // Security stamp for session revocation validation
            new(AuthConstants.SecurityStampClaim, user.SecurityStamp),
            // Session lifecycle claims for absolute lifetime and idle timeout
            new(AuthConstants.SessionCreatedAtClaim, now.ToString("O")),
            new(AuthConstants.LastActivityAtClaim, now.ToString("O")),
            // Intentionally no MfaAuthenticatedClaim or AdminRoleClaim
        };

        var identity_ = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity_);

        await _auditService.RecordAuditAsync(new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.InteractiveLoginRecoveryCodeSuccess,
            AuditOutcomes.Success,
            "User",
            ActorUserId: user.Id,
            Metadata: new Dictionary<string, object?>
            {
                ["RecoveryCodeUsed"] = true
            }),
            CancellationToken.None);

        await _db.SaveChangesAsync();

        _logger.LogWarning("Recovery code used for user {UserId} — MFA re-enrollment required", user.Id);

        return new InteractiveLoginResult(true, "MFA re-enrollment required after recovery code use", principal);
    }

    /// <summary>
    /// Validates a TOTP code against the stored secret for the given MFA state.
    /// The secret is decrypted from <see cref="MfaState.MfaProtectedData"/>.
    /// Uses a standard 30-second window with 1 step tolerance (forward/backward).
    /// </summary>
    private bool ValidateTotpCode(MfaState mfaState, string totpCode)
    {
        if (string.IsNullOrWhiteSpace(mfaState.MfaProtectedData))
        {
            _logger.LogWarning("MFA state for user {UserId} has no TOTP secret stored", mfaState.UserId);
            return false;
        }

        try
        {
            var plaintextSecret = _secretProtector.Unprotect(mfaState.MfaProtectedData);
            if (string.IsNullOrWhiteSpace(plaintextSecret))
            {
                return false;
            }

            var secretBytes = Base32Encoding.ToBytes(plaintextSecret);
            var totp = new Totp(secretBytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6);

            // Validate with 1-step window (forward/backward) per RFC 6238
            long timeWindowUsed;
            return totp.VerifyTotp(totpCode, out timeWindowUsed, new VerificationWindow(previous: 1, future: 1));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TOTP validation failed for user {UserId}", mfaState.UserId);
            return false;
        }
    }

    /// <summary>
    /// **Future capability placeholder — NOT available in V1.0.0.**
    /// V1 MFA is TOTP-only per user decision. This method always fails closed
    /// to prevent any accidental use.
    /// </summary>
    public PasskeyAssertionResult AssertPasskey(string credentialId)
    {
        // Fail closed — no passkey support in V1
        return new PasskeyAssertionResult(false, "Passkey/FIDO2 login is not supported in V1.0.0");
    }

    /// <summary>
    /// Creates a cookie authentication properties with absolute lifetime (60 minutes).
    /// Idle timeout is enforced via cookie OnValidatePrincipal using the last_activity_at claim.
    /// No remember-me/persistent login in V1.
    /// </summary>
    public static AuthenticationProperties CreateSessionProperties()
    {
        return new AuthenticationProperties
        {
            IsPersistent = false,
            ExpiresUtc = DateTimeOffset.UtcNow.Add(AuthConstants.SessionAbsoluteLifetime),
            AllowRefresh = false,
        };
    }

    private async Task AuditLoginFailure(Guid? userId, string reason, string failureMessage)
    {
        await _auditService.RecordAuditAsync(new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.InteractiveLoginFailure,
            AuditOutcomes.Failure,
            "User",
            ActorUserId: userId,
            Metadata: new Dictionary<string, object?>
            {
                ["Reason"] = reason,
                ["FailureMessage"] = failureMessage
            }),
            CancellationToken.None);
    }

    private async Task AuditTotpFailure(Guid userId, string reason, string failureMessage)
    {
        await _auditService.RecordAuditAsync(new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.InteractiveLoginTotpFailure,
            AuditOutcomes.Failure,
            "User",
            ActorUserId: userId,
            Metadata: new Dictionary<string, object?>
            {
                ["Reason"] = reason,
                ["FailureMessage"] = failureMessage
            }),
            CancellationToken.None);
    }

    private static InteractiveLoginResult Failure(string reason)
        => new(false, reason, null);
}
