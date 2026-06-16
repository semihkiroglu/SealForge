namespace SealForge.Domain.Entities;

/// <summary>
/// Tracks MFA lifecycle state for a user.
/// This entity stores state flags and protected (encrypted) TOTP secrets.
/// No plaintext TOTP secrets, FIDO keys, recovery codes, or PINs are stored here.
/// </summary>
public class MfaState
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public bool Enrolled { get; private set; }
    public bool ResetRequired { get; private set; }
    public bool RecoveryCodeReenrollRequired { get; private set; }
    /// <summary>Encrypted TOTP secret (protected at rest using ISecretProtector).</summary>
    public string? MfaProtectedData { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private MfaState() { } // EF Core

    public MfaState(Guid userId)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Enrolled = false;
        ResetRequired = false;
        RecoveryCodeReenrollRequired = false;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void MarkEnrolled(string? protectedTotpData = null)
    {
        Enrolled = true;
        ResetRequired = false;
        if (protectedTotpData != null)
            MfaProtectedData = protectedTotpData;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void MarkResetRequired()
    {
        ResetRequired = true;
        Enrolled = false;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void MarkRecoveryCodeReenrollRequired()
    {
        RecoveryCodeReenrollRequired = true;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void ClearRecoveryCodeReenrollRequired()
    {
        RecoveryCodeReenrollRequired = false;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void SetProtectedTotpData(string protectedData)
    {
        MfaProtectedData = protectedData;
        UpdatedAt = DateTimeOffset.UtcNow;
    }
}
