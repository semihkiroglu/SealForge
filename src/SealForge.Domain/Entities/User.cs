namespace SealForge.Domain.Entities;

/// <summary>
/// A user aggregate root. Each user may have one or more identities (local, LDAP).
/// MFA state is tracked per user.
/// </summary>
public class User
{
    private readonly List<UserIdentity> _identities = new();

    public Guid Id { get; private set; }
    public string DisplayName { get; private set; } = null!;
    public string Email { get; private set; } = null!;
    public bool Enabled { get; private set; } = true;
    public bool IsAdmin { get; private set; }
    public bool MfaEnrolled { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<UserIdentity> Identities => _identities.AsReadOnly();

    private User() { } // EF Core

    public User(string displayName, string email, bool isAdmin = false)
    {
        Id = Guid.NewGuid();
        DisplayName = displayName;
        Email = email;
        IsAdmin = isAdmin;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public void AddIdentity(UserIdentity identity)
    {
        identity.UserId = Id;
        _identities.Add(identity);
    }

    public void SetIsAdmin(bool isAdmin)
    {
        IsAdmin = isAdmin;
    }
}
