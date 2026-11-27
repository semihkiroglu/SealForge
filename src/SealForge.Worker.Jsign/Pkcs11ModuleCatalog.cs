namespace SealForge.Worker.Jsign;

/// <summary>
/// Enumerates the read-only vendor module mount for Admin module selection.
/// Candidate discovery never loads a library; only explicitly selected paths
/// are passed to the isolated scanner.
/// </summary>
public static class Pkcs11ModuleCatalog
{
    // Fixed in-container target of the read-only PKCS11_DIR mount.
    public const string VendorModuleDirectory = "/usr/lib/pkcs11";

    public static IReadOnlyList<string> DiscoverCandidates(string? directory = null)
    {
        var root = string.IsNullOrWhiteSpace(directory) ? VendorModuleDirectory : directory;
        if (!Directory.Exists(root))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateFiles(root, "*.so", SearchOption.TopDirectoryOnly)
                .Where(File.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }
}
