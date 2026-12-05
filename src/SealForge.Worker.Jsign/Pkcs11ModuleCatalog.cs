namespace SealForge.Worker.Jsign;

/// <summary>
/// Enumerates the bundled OpenSC layouts and the read-only vendor module mount
/// for Admin module selection. Candidate discovery never loads a library; only
/// explicitly selected paths are passed to the isolated scanner.
/// </summary>
public static class Pkcs11ModuleCatalog
{
    // Fixed in-container target of the read-only PKCS11_DIR mount.
    public const string VendorModuleDirectory = "/usr/lib/pkcs11";

    /// <summary>Bundled OpenSC module layouts supported by the worker image.</summary>
    private static readonly List<string> ExtraTrustedRoots = new();

    /// <summary>
    /// Test-only seam for synthetic temporary module trees. Production never
    /// calls this; the default allowlist remains the fixed vendor mount plus
    /// the bundled OpenSC layouts.
    /// </summary>
    internal static void AddTrustedRootForTests(string root)
    {
        if (!string.IsNullOrWhiteSpace(root))
            ExtraTrustedRoots.Add(Path.GetFullPath(root));
    }

    public static readonly IReadOnlyList<string> BundledModuleCandidates =
    [
        "/usr/lib/x86_64-linux-gnu/opensc-pkcs11.so",
        "/usr/lib/aarch64-linux-gnu/opensc-pkcs11.so",
        "/usr/lib/opensc-pkcs11.so",
        "/usr/local/lib/opensc-pkcs11.so",
        "/usr/lib64/opensc-pkcs11.so"
    ];

    public static IReadOnlyList<string> DiscoverBundledCandidates(IEnumerable<string>? candidates = null)
        => (candidates ?? BundledModuleCandidates)
            .Where(File.Exists)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// A configured module may only be loaded from the fixed read-only vendor
    /// mount or one of the bundled OpenSC layouts. This prevents a config or DB
    /// value from turning the worker into an arbitrary native-library loader.
    /// </summary>
    public static bool IsTrustedModulePath(
        string path,
        IReadOnlyList<string>? allowedRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path.Trim());
        }
        catch (Exception)
        {
            return false;
        }

        // Resolve a symlink before the root check so a link inside the vendor
        // mount cannot point at an arbitrary library outside it.
        if (File.Exists(fullPath))
        {
            try
            {
                var resolved = new FileInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is not null)
                    fullPath = Path.GetFullPath(resolved.FullName);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        var effectiveRoots = allowedRoots ?? [VendorModuleDirectory, .. ExtraTrustedRoots];
        foreach (var root in effectiveRoots)
        {
            var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            if (fullPath.Equals(rootPath, StringComparison.Ordinal) ||
                fullPath.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return true;
        }

        return BundledModuleCandidates
            .Select(Path.GetFullPath)
            .Contains(fullPath, StringComparer.Ordinal);
    }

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
