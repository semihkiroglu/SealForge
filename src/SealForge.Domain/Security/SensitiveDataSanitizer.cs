using System.Text.RegularExpressions;

namespace SealForge.Domain.Security;

/// <summary>
/// Shared sanitizer for sensitive data patterns across the domain.
/// Prevents PINs, secrets, private keys, file contents, request bodies,
/// and command-line secrets (e.g., --storepass) from being persisted in
/// audit logs, job events, or failure reasons.
/// </summary>
public static partial class SensitiveDataSanitizer
{
    /// <summary>
    /// Sanitizes the input by replacing known sensitive patterns with [REDACTED].
    /// Returns an empty string if input is null or whitespace.
    /// </summary>
    public static string Sanitize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var result = SensitivePatternRegex().Replace(input, "[REDACTED]");
        return result;
    }

    /// <summary>
    /// Sanitizes the input, returning null if the input was null.
    /// </summary>
    public static string? SanitizeNullable(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return input;

        return SensitivePatternRegex().Replace(input, "[REDACTED]");
    }

    [GeneratedRegex(
        @"\b(pin|secret|privateKey|fileContent|requestBody)[=:]\s*\S+|--storepass[= ]\s*\S+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SensitivePatternRegex();
}
