using System.ComponentModel.DataAnnotations.Schema;

namespace SealForge.Domain.Entities;

/// <summary>
/// An authentication realm record.
///
/// SealForge uses realm-based authentication: the login flow selects one enabled
/// realm instead of switching a global authentication mode. The only built-in
/// realm in V1 is <c>local</c>; all other realms are LDAP-backed.
/// </summary>
public class AuthRealm
{
    public const string LocalRealmName = "local";

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public bool IsBuiltIn { get; private set; }
    public bool Enabled { get; private set; } = true;

    /// <summary>
    /// Whether this realm may be selected on the login screen.
    /// The local realm is always login-enabled.
    /// </summary>
    public bool LoginEnabled { get; private set; } = true;

    // Compatibility alias for the original database/property name. The logical
    // contract name is LoginEnabled; persistence keeps the existing column until
    // the next schema migration is intentionally introduced.
    [NotMapped]
    public bool ShowOnLogin => LoginEnabled;

    /// <summary>True only for the immutable V1 built-in local realm.</summary>
    [NotMapped]
    public bool IsLocal => IsBuiltIn &&
        string.Equals(Name, LocalRealmName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for V1 LDAP-backed realms.</summary>
    [NotMapped]
    public bool IsLdap => !IsBuiltIn;

    public string? LdapServer { get; private set; }
    public int? LdapPort { get; private set; }
    public string? LdapBindDn { get; private set; }
    public string? LdapBindSecret { get; private set; } // Encrypted at rest in DB
    public string? LdapBaseDn { get; private set; }
    public string? LdapFilter { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private AuthRealm() { } // EF Core

    public AuthRealm(string name, string displayName, bool isBuiltIn)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Realm name is required.", nameof(name));

        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Realm display name is required.", nameof(displayName));

        if (isBuiltIn && !string.Equals(name, LocalRealmName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The only built-in realm is 'local'.", nameof(name));

        if (!isBuiltIn && string.Equals(name, LocalRealmName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The 'local' realm must be built-in.", nameof(name));

        Id = Guid.NewGuid();
        Name = name;
        DisplayName = displayName;
        IsBuiltIn = isBuiltIn;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Enables or disables the realm. The built-in local realm cannot be disabled.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        if (IsLocal && !enabled)
            throw new InvalidOperationException("The built-in local realm cannot be disabled.");

        Enabled = enabled;
    }

    /// <summary>
    /// Controls visibility on the login screen. The local realm cannot be hidden.
    /// </summary>
    public void SetLoginEnabled(bool enabled)
    {
        if (IsLocal && !enabled)
            throw new InvalidOperationException("The built-in local realm must remain enabled on the login screen.");

        LoginEnabled = enabled;
    }

    /// <summary>
    /// Repairs the built-in realm invariant after loading legacy data.
    /// </summary>
    public void EnsureBuiltInAvailable()
    {
        if (!IsLocal)
            return;

        Enabled = true;
        LoginEnabled = true;
    }
}
