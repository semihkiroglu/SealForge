using System.Text.RegularExpressions;

namespace SealForge.Domain.Security;

/// <summary>
/// Shared sanitizer for sensitive data patterns across the domain.
/// Prevents passwords, API keys, recovery/setup codes, TOTP/bind/token secrets,
/// PINs, private keys, file contents, request bodies, and command-line secrets
/// (e.g., --storepass) from being persisted in audit logs, job events, or
/// failure reasons.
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

    // Structured/blob fields are fail-closed: nested JSON, PEM, and file content have
    // no safe regex delimiter, so redact everything from that key to the end. Other
    // quoted values retain safe suffix text.
    [GeneratedRegex(
        @"(?:""?(?:requestBody|privateKey|fileContent)""?\s*[=:]\s*.*)|(?:""?(password|apiKey|api_key|apikey|recoveryCode|setupCode|totpSecret|bindSecret|plaintextCode|tokenPin|token_pin|pin|secret)""?\s*[=:]\s*(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|[^\s,;}\]]+))|(?:--storepass(?:=|\s+)\s*(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|\S+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline)]
    private static partial Regex SensitivePatternRegex();
}
