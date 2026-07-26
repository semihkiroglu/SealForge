namespace SealForge.Domain.Entities;

/// <summary>
/// Links an API client or user to a specific signing profile/assignment.
/// </summary>
public class SigningAssignment
{
    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public Guid? ApiClientId { get; private set; }
    public Guid? UserId { get; private set; }
    public string? CertificateThumbprint { get; private set; }
    public bool Enabled { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }

    public ApiClient? ApiClient { get; private set; }

    private SigningAssignment() { } // EF Core

    public SigningAssignment(string name)
    {
        Id = Guid.NewGuid();
        Name = name;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public void Configure(
        string name,
        Guid? userId,
        Guid? apiClientId,
        string? certificateThumbprint,
        bool enabled)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Assignment name is required.", nameof(name));

        var hasUser = userId.HasValue && userId.Value != Guid.Empty;
        var hasApiClient = apiClientId.HasValue && apiClientId.Value != Guid.Empty;
        if (hasUser == hasApiClient)
            throw new ArgumentException("Exactly one user or API client must be assigned.");

        Name = name.Trim();
        UserId = hasUser ? userId : null;
        ApiClientId = hasApiClient ? apiClientId : null;
        CertificateThumbprint = string.IsNullOrWhiteSpace(certificateThumbprint)
            ? null
            : certificateThumbprint.Trim();
        Enabled = enabled;
    }
}
