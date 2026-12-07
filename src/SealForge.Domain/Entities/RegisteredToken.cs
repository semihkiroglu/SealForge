namespace SealForge.Domain.Entities;

/// <summary>An enrolled physical token. Retirement never transfers its permissions.</summary>
public sealed class RegisteredToken
{
    public Guid Id { get; private set; }
    public ulong SlotId { get; private set; }
    public string ModulePath { get; private set; } = null!;
    public string Label { get; private set; } = null!;
    public string Serial { get; private set; } = null!;
    public string Manufacturer { get; private set; } = null!;
    public string TimestampUrl { get; private set; } = string.Empty;
    public bool PinPersist { get; private set; }
    public bool Enabled { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public List<TokenCertificate> Certificates { get; private set; } = [];

    private RegisteredToken() { }

    public RegisteredToken(ulong slotId, string modulePath, string label, string serial, string manufacturer)
    {
        if (string.IsNullOrWhiteSpace(modulePath) || !Path.IsPathFullyQualified(modulePath) ||
            !IsSharedObjectPath(modulePath) || modulePath.Any(c => char.IsControl(c) || c is '"' or '\''))
            throw new ArgumentException("An absolute Linux PKCS#11 module path is required.", nameof(modulePath));
        if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(manufacturer))
            throw new ArgumentException("A token serial and manufacturer are required for stable identity.");
        Id = Guid.NewGuid();
        SlotId = slotId;
        ModulePath = modulePath;
        Label = label.Trim();
        Serial = serial.Trim();
        Manufacturer = manufacturer.Trim();
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Stores the signing policy owned by this token. The caller normalizes and
    /// validates the URL; a blank value is valid to store and blocks signing.
    /// </summary>
    public void SetOperationalSettings(string timestampUrl, bool pinPersist)
    {
        TimestampUrl = timestampUrl ?? throw new ArgumentNullException(nameof(timestampUrl));
        PinPersist = pinPersist;
    }

    public void Retire() => Enabled = false;

    // Versioned vendor modules such as libeToken.so.10.9.6885 are valid load targets.
    private static bool IsSharedObjectPath(string path)
    {
        var fileName = Path.GetFileName(path);
        var marker = fileName.LastIndexOf(".so", StringComparison.Ordinal);
        if (marker <= 0)
            return false;
        var suffix = fileName[(marker + 3)..];
        if (suffix.Length == 0)
            return true;
        if (suffix[0] != '.')
            return false;
        return suffix[1..].Split('.', StringSplitOptions.None)
            .All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }
}
