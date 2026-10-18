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
    public const string DefaultLdapFilter = "(uid={0})";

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
    /// Configures an LDAP-backed realm. The built-in local realm must never carry
    /// LDAP connection settings.
    /// </summary>
    public void ConfigureLdap(
        string server,
        int port,
        string baseDn,
        string? bindDn,
        string? bindSecret,
        string? filter)
    {
        if (IsLocal)
            throw new InvalidOperationException("The built-in local realm cannot be configured as an LDAP realm.");

        if (string.IsNullOrWhiteSpace(server))
            throw new ArgumentException("LDAP server is required.", nameof(server));

        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "LDAP port must be between 1 and 65535.");

        if (string.IsNullOrWhiteSpace(baseDn))
            throw new ArgumentException("Base DN is required.", nameof(baseDn));

        LdapServer = server.Trim();
        LdapPort = port;
        LdapBaseDn = baseDn.Trim();
        LdapBindDn = string.IsNullOrWhiteSpace(bindDn) ? null : bindDn.Trim();
        // Plaintext stays on the entity; the DbContext converter protects it at rest.
        LdapBindSecret = string.IsNullOrEmpty(bindSecret) ? null : bindSecret;
        LdapFilter = string.IsNullOrWhiteSpace(filter) ? DefaultLdapFilter : filter.Trim();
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
