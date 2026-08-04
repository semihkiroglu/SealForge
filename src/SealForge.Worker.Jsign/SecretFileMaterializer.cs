using System.Security.Cryptography;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Creates and cleans up short-lived owner-only secret files. The configured
/// directory should be a RAM-backed filesystem (the production default is
/// under /dev/shm); a caller can provide a test or deployment-specific path.
/// </summary>
public sealed class SecretFileMaterializer : ISecretFileMaterializer
{
    private readonly string _directory;

    public SecretFileMaterializer(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A secret lease directory is required.", nameof(directory));

        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
        EnsureUnixMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public async Task<SecretFileLease> MaterializeAsync(
        ReadOnlyMemory<byte> secret,
        string purpose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var filePath = Path.Combine(
            _directory,
            $"sealforge-{SanitizePurpose(purpose)}-{Guid.NewGuid():N}.lease");

        try
        {
            await using (var stream = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                options: FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(secret, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            EnsureUnixMode(filePath, UnixFileMode.UserRead);
            return new SecretFileLease(filePath, CleanupAsync);
        }
        catch
        {
            TryDelete(filePath);
            throw;
        }
    }

    private static async ValueTask CleanupAsync(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!File.Exists(filePath))
                return;

            // The lease is owner-readable only. Temporarily add owner-write so
            // the bytes can be overwritten before unlinking the file.
            TrySetUnixMode(
                filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var length = new FileInfo(filePath).Length;
            await using (var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                options: FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                var zeroBuffer = new byte[4096];
                long remaining = length;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(remaining, zeroBuffer.Length);
                    await stream.WriteAsync(zeroBuffer.AsMemory(0, count), cancellationToken);
                    remaining -= count;
                }

                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
                CryptographicOperations.ZeroMemory(zeroBuffer);
            }
        }
        catch (OperationCanceledException)
        {
            // Cleanup is best effort. Still attempt unlink below.
        }
        catch (IOException)
        {
            // Still attempt unlink below.
        }
        catch (UnauthorizedAccessException)
        {
            // Still attempt unlink below.
        }
        finally
        {
            TryDelete(filePath);
        }
    }

    private static string SanitizePurpose(string purpose)
    {
        if (string.IsNullOrWhiteSpace(purpose))
            return "secret";

        var chars = purpose
            .Trim()
            .Select(character => char.IsLetterOrDigit(character) ? character : '-')
            .ToArray();
        var value = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(value) ? "secret" : value[..Math.Min(value.Length, 32)];
    }

    private static void EnsureUnixMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        try
        {
            File.SetUnixFileMode(path, mode);
            if (new FileInfo(path).UnixFileMode != mode)
                throw new IOException("Secret lease permissions could not be enforced.");
        }
        catch (IOException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("Secret lease permissions could not be enforced.", ex);
        }
    }

    private static void TrySetUnixMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (IOException)
        {
            // The actual file access still fails closed if permissions cannot
            // be applied; callers validate the resulting status where needed.
        }
        catch (UnauthorizedAccessException)
        {
            // See above.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup only.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }
}
