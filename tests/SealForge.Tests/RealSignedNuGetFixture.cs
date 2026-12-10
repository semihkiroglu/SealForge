using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;

namespace SealForge.Tests;

/// <summary>
/// Locates a real NuGet.org repository-signed package from the local NuGet
/// cache and the SDK timestamp bundle, so the verifier can be exercised with
/// the real <c>dotnet nuget verify</c> command and a genuine RFC 3161 token.
/// </summary>
internal static class RealSignedNuGetFixture
{
    public const string TimestampOid = "1.2.840.113549.1.9.16.2.14";

    public sealed record Fixture(
        string PackagePath,
        string TimestampBundlePath,
        string DotnetPath,
        string SignerFingerprint);

    public static Fixture? Find(out string? unavailableReason)
    {
        try
        {
            return FindCore(out unavailableReason);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            unavailableReason = "The real signed NuGet fixture could not be inspected.";
            return null;
        }
    }

    private static Fixture? FindCore(out string? unavailableReason)
    {
        unavailableReason = null;
        var dotnet = FindDotnet(out var dotnetRoot);
        if (dotnet is null || dotnetRoot is null)
        {
            unavailableReason = "The dotnet CLI or its timestamp trust bundle is unavailable.";
            return null;
        }

        var bundle = FindTimestampBundle(dotnetRoot);
        if (bundle is null)
        {
            unavailableReason = "The SDK timestamp trust bundle is unavailable.";
            return null;
        }

        foreach (var package in FindCandidatePackages().Take(300))
        {
            var fingerprint = TryReadRepositorySigner(package);
            if (fingerprint is not null)
                return new Fixture(package, bundle, dotnet, fingerprint);
        }

        unavailableReason = "No NuGet.org repository-signed package with a timestamp is cached.";
        return null;
    }

    private static string? FindDotnet(out string? dotnetRoot)
    {
        dotnetRoot = null;
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"),
            Environment.ProcessPath,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "dotnet"),
            "/usr/bin/dotnet",
            "/usr/local/bin/dotnet",
            "/usr/share/dotnet/dotnet"
        };
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) ||
                !string.Equals(Path.GetFileNameWithoutExtension(candidate), "dotnet",
                    StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(candidate))
                continue;

            var resolved = candidate;
            try
            {
                var target = File.ResolveLinkTarget(candidate, returnFinalTarget: true);
                if (target is not null)
                    resolved = target.FullName;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException)
            {
                // Keep the unresolved path; the root lookup below will skip it.
            }

            var root = Path.GetDirectoryName(resolved);
            if (root is not null && Directory.Exists(Path.Combine(root, "sdk")))
            {
                dotnetRoot = root;
                return resolved;
            }
        }

        return null;
    }

    private static string? FindTimestampBundle(string dotnetRoot)
    {
        var sdkDirectory = Path.Combine(dotnetRoot, "sdk");
        if (!Directory.Exists(sdkDirectory))
            return null;

        return Directory.EnumerateDirectories(sdkDirectory)
            .OrderByDescending(directory => Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase)
            .Select(directory => Path.Combine(directory, "trustedroots", "timestampctl.pem"))
            .FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> FindCandidatePackages()
    {
        var roots = (Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".nuget",
                "packages"))
            .Distinct(StringComparer.Ordinal);

        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> packages;
            try
            {
                packages = Directory.EnumerateFiles(root, "*.nupkg", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToArray();
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var package in packages)
                yield return package;
        }
    }

    private static string? TryReadRepositorySigner(string packagePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var entry = archive.GetEntry(".signature.p7s");
            if (entry is null || entry.Length is <= 0 or > 1024 * 1024)
                return null;

            using var stream = entry.Open();
            using var buffer = new MemoryStream((int)entry.Length);
            stream.CopyTo(buffer);
            var cms = new SignedCms();
            cms.Decode(buffer.ToArray());
            if (cms.SignerInfos.Count != 1)
                return null;
            var signer = cms.SignerInfos[0];
            var certificate = signer.Certificate;
            if (certificate is null ||
                !certificate.Subject.Contains(
                    "NuGet.org Repository by Microsoft", StringComparison.OrdinalIgnoreCase) ||
                !signer.UnsignedAttributes.Cast<CryptographicAttributeObject>()
                    .Any(attribute => attribute.Oid.Value == TimestampOid))
                return null;

            return Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
        }
        catch (Exception error) when (
            error is IOException or InvalidDataException or CryptographicException or
                UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Runs only when a real signed NuGet package and SDK trust bundle exist.</summary>
public sealed class RealSignedNuGetFactAttribute : FactAttribute
{
    public RealSignedNuGetFactAttribute()
    {
        if (RealSignedNuGetFixture.Find(out var reason) is null)
            Skip = reason;
    }
}
