namespace SealForge.Domain.Entities;

/// <summary>
/// A user identity tied to a specific auth realm.
/// Local users store a password hash; LDAP users store a distinguished name (no password).
/// LDAP users are not auto-provisioned — they must be created by an admin.
/// Local and LDAP identities are distinct records and are not auto-merged by username.
/// </summary>
public class UserIdentity
{
    public Guid Id { get; private set; }
    public Guid UserId { get; internal set; }
    public Guid AuthRealmId { get; private set; }
    public string Username { get; private set; } = null!;
    public string? PasswordHash { get; private set; } // Non-null only for local users
    public string? DistinguishedName { get; private set; } // Non-null only for LDAP users
    public bool Enabled { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }

    // Navigation properties
    public AuthRealm? AuthRealm { get; private set; }

    private UserIdentity() { } // EF Core

    /// <summary>
    /// Creates a new user identity for a local (password-based) realm.
    /// </summary>
    public UserIdentity(string username, AuthRealm authRealm, string passwordHash)
    {
        Id = Guid.NewGuid();
        Username = username;
        AuthRealmId = authRealm.Id;
        AuthRealm = authRealm;
        PasswordHash = passwordHash;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Creates a new user identity for an LDAP realm. LDAP password must never be stored.
    /// </summary>
    public UserIdentity(string username, AuthRealm authRealm, string distinguishedName, bool isLdap)
    {
        Id = Guid.NewGuid();
        Username = username;
        AuthRealmId = authRealm.Id;
        AuthRealm = authRealm;
        DistinguishedName = distinguishedName;
        PasswordHash = null; // LDAP password never stored
        CreatedAt = DateTimeOffset.UtcNow;
    }
}
