using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using SealForge.Domain.Security;

namespace SealForge.Domain.Entities;

/// <summary>
/// An immutable audit event record. Audit must not store secrets, PINs, private keys,
/// raw token responses, file contents, sensitive exception details, or full request bodies.
/// Sanitization is applied at construction time and can be re-run via <see cref="Sanitize"/>.
/// </summary>
public partial class AuditEvent
{
    private static readonly Regex ProhibitedFieldPattern = ProhibitedFieldRegex();

    public Guid Id { get; private set; }
    public string Category { get; private set; } = null!;
    public string SanitizedData { get; private set; } = null!;
    public DateTimeOffset OccurredAt { get; private set; }

    private AuditEvent() { } // EF Core

    public AuditEvent(string category, string initialData)
    {
        Id = Guid.NewGuid();
        Category = category;
        SanitizedData = StripProhibitedContent(initialData);
        OccurredAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Sanitizes the stored data by stripping prohibited fields/patterns.
    /// Idempotent — safe to call multiple times.
    /// </summary>
    public void Sanitize()
    {
        SanitizedData = StripProhibitedContent(SanitizedData);
    }

    /// <summary>
    /// Static helper to sanitize a dictionary of fields, removing any that match
    /// prohibited patterns.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> SanitizeFields(IDictionary<string, object?> fields)
    {
        var sanitized = new Dictionary<string, object?>();
        foreach (var kvp in fields)
        {
            if (!ProhibitedFieldPattern.IsMatch(kvp.Key))
            {
                sanitized[kvp.Key] = kvp.Value;
            }
        }
        return new ReadOnlyDictionary<string, object?>(sanitized);
    }

    private static string StripProhibitedContent(string data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return data;

        // Delegate to the shared sanitizer for value-level patterns
        // (pin=xxx, secret=xxx, privateKey=xxx, fileContent=xxx,
        //  requestBody=xxx, --storepass xxx)
        return SensitiveDataSanitizer.Sanitize(data);
    }

    [GeneratedRegex(@"^(pin|secret|privateKey|fileContent|requestBody)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProhibitedFieldRegex();
}
