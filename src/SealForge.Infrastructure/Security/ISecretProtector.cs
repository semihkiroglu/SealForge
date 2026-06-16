namespace SealForge.Infrastructure.Security;

/// <summary>
/// Protects sensitive configuration values at rest (e.g. LDAP bind secrets).
/// V1 ships with a no-op implementation; real encryption is deployment-specific.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}
