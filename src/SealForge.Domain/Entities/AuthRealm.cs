namespace SealForge.Domain.Entities;

/// <summary>
/// An authentication realm record. Auth realms are managed records, not enum/config auth modes.
/// Built-in "Local" realm and Admin UI-managed LDAP realms.
/// </summary>
public class AuthRealm
{
    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public bool IsBuiltIn { get; private set; }
    public bool Enabled { get; private set; } = true;
    public bool ShowOnLogin { get; private set; } = true;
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
        Id = Guid.NewGuid();
        Name = name;
        DisplayName = displayName;
        IsBuiltIn = isBuiltIn;
        CreatedAt = DateTimeOffset.UtcNow;
    }
}
