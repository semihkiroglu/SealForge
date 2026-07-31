using System.Security.Cryptography;

namespace SealForge.Infrastructure.Security;

/// <summary>
/// Centralized recovery code generator producing the standard sf-XXXX-XXXX format.
/// Each code is 64 bits of entropy (8 random bytes → 16 hex chars), prefixed
/// with "sf-" and hyphen-grouped for readability.
/// </summary>
public static class RecoveryCodeGenerator
{
    private const string Prefix = "sf-";

    /// <summary>
    /// Generates a single recovery code in the sf-XXXX-XXXX format.
    /// </summary>
    public static string Generate()
    {
        var bytes = new byte[8]; // 16 hex chars = 64 bits
        RandomNumberGenerator.Fill(bytes);
        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"{Prefix}{hex[..4]}-{hex[4..]}";
    }

    /// <summary>
    /// Generates a batch of unique recovery codes.
    /// </summary>
    /// <param name="count">Number of codes to generate (default 10).</param>
    public static List<string> GenerateBatch(int count = 10)
    {
        var codes = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            codes.Add(Generate());
        }
        return codes;
    }
}
