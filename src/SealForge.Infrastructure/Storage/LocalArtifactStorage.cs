using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Storage;

/// <summary>
/// Local filesystem implementation of IArtifactStorage.
/// Stores artifacts under a base directory. Rejects path traversal references.
/// </summary>
public class LocalArtifactStorage : IArtifactStorage
{
    private readonly string _baseDirectory;

    public LocalArtifactStorage(string baseDirectory)
    {
        _baseDirectory = baseDirectory;
        Directory.CreateDirectory(_baseDirectory);
    }

    public async Task<string> StoreAsync(string sourcePath, string category, CancellationToken cancellationToken = default)
    {
        var fileName = $"{Guid.NewGuid():N}_{Path.GetFileName(sourcePath)}";
        var subDir = Path.Combine(_baseDirectory, category);
        Directory.CreateDirectory(subDir);

        var destPath = Path.Combine(subDir, fileName);
        await using var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        await CopyToNewFileAsync(sourceStream, destPath, cancellationToken);

        // Return relative path as artifact reference
        return Path.Combine(category, fileName);
    }

    public async Task<string> StoreInputAsync(Stream stream, string fileName, CancellationToken cancellationToken = default)
    {
        // The client-supplied display name must never select a physical path.
        // Keep only a short, safe extension; the stored name is server-generated.
        var extension = Path.GetExtension(fileName ?? string.Empty);
        if (extension.Length is 0 or > 32 ||
            extension.Any(character => char.IsControl(character) ||
                character is '/' or '\\' || character == Path.DirectorySeparatorChar))
        {
            extension = string.Empty;
        }

        var storedName = $"{Guid.NewGuid():N}{extension}";
        var subDir = Path.Combine(_baseDirectory, "input");
        Directory.CreateDirectory(subDir);

        var destPath = Path.Combine(subDir, storedName);
        await CopyToNewFileAsync(stream, destPath, cancellationToken);

        return Path.Combine("input", storedName);
    }

    public Task<string> PrepareForProcessingAsync(string artifactReference, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveArtifactPath(artifactReference);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Artifact not found: {artifactReference}", fullPath);

        return Task.FromResult(fullPath);
    }

    public Task<Stream> RetrieveAsync(string artifactReference, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveArtifactPath(artifactReference);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Artifact not found: {artifactReference}", fullPath);

        return Task.FromResult<Stream>(new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    public Task DeleteAsync(string artifactReference, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveArtifactPath(artifactReference);
        if (File.Exists(fullPath))
            File.Delete(fullPath);

        return Task.CompletedTask;
    }

    public Task DeleteInputAsync(string inputPath, CancellationToken cancellationToken = default)
    {
        if (File.Exists(inputPath))
            File.Delete(inputPath);

        return Task.CompletedTask;
    }

    public Task<long> GetAvailableFreeSpaceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var driveInfo = new DriveInfo(
                string.IsNullOrEmpty(_baseDirectory)
                    ? Directory.GetCurrentDirectory()
                    : _baseDirectory);
            return Task.FromResult(driveInfo.AvailableFreeSpace);
        }
        catch
        {
            // If DriveInfo fails (e.g. non-rooted path), return max as unknown
            return Task.FromResult(long.MaxValue);
        }
    }

    private static async Task CopyToNewFileAsync(
        Stream sourceStream,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var destinationCreated = false;
        try
        {
            await using var destinationStream = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write);
            destinationCreated = true;
            await sourceStream.CopyToAsync(destinationStream, cancellationToken);
        }
        catch (Exception copyException) when (destinationCreated)
        {
            try
            {
                File.Delete(destinationPath);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "Artifact copy failed and its partial file could not be removed.",
                    copyException,
                    cleanupException);
            }

            throw;
        }
    }

    private string ResolveArtifactPath(string artifactReference)
    {
        GuardAgainstTraversal(artifactReference);

        var normalized = artifactReference.Replace('\\', '/');
        if (Path.IsPathRooted(normalized))
            throw new InvalidOperationException($"Artifact reference must be relative: {artifactReference}");

        var root = Path.GetFullPath(_baseDirectory);
        var candidate = Path.GetFullPath(Path.Combine(root, normalized));
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (candidate == root || !candidate.StartsWith(rootPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"Path traversal detected in artifact reference: {artifactReference}");

        EnsureNoSymlink(root, candidate);
        return candidate;
    }

    private static void GuardAgainstTraversal(string artifactReference)
    {
        if (string.IsNullOrWhiteSpace(artifactReference))
            throw new ArgumentException("Artifact reference must not be null or empty.", nameof(artifactReference));

        var normalized = artifactReference.Replace('\\', '/');
        if (Path.IsPathRooted(normalized) ||
            normalized.Contains("../", StringComparison.Ordinal) ||
            normalized.Contains("..%2f", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Path traversal detected in artifact reference: {artifactReference}");
    }

    private static void EnsureNoSymlink(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        var current = root;
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
                continue;

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    $"Artifact reference resolves through a symbolic link: {candidate}");
        }
    }
}
