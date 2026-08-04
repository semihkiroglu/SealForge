using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Explicit development-only adapter for the legacy token_pin file. It uses
/// the same lease/materializer contract as the encrypted store so consumers do
/// not contain a second direct-file code path.
/// </summary>
public sealed class LegacyFileSecretLeaseProvider : ISecretFileLeaseProvider
{
    private readonly string? _sourcePath;
    private readonly SecretFileMaterializer _materializer;

    public LegacyFileSecretLeaseProvider(string? sourcePath, string leaseDirectory)
    {
        _sourcePath = string.IsNullOrWhiteSpace(sourcePath)
            ? null
            : Path.GetFullPath(sourcePath);
        _materializer = new SecretFileMaterializer(leaseDirectory);
    }

    public async Task<SecretFileLease?> AcquireLeaseAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        var status = await GetStatusAsync(secretName, cancellationToken);
        if (!status.Available || _sourcePath is null)
            return null;

        var value = await File.ReadAllTextAsync(_sourcePath, cancellationToken);
        var trimmed = value.TrimEnd('\r', '\n');
        var bytes = Encoding.UTF8.GetBytes(trimmed);
        try
        {
            return await _materializer.MaterializeAsync(bytes, secretName, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public Task<SecretFileLeaseStatus> GetStatusAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_sourcePath is null)
        {
            return Task.FromResult(new SecretFileLeaseStatus(
                Configured: false,
                Exists: false,
                Readable: false,
                OwnerOnly: false,
                HasContent: false,
                Available: false,
                IsEncryptedStore: false,
                IsZeroized: false,
                Source: "legacy-file",
                FailureCode: "NOT_CONFIGURED"));
        }

        if (!File.Exists(_sourcePath))
        {
            return Task.FromResult(new SecretFileLeaseStatus(
                Configured: true,
                Exists: false,
                Readable: false,
                OwnerOnly: false,
                HasContent: false,
                Available: false,
                IsEncryptedStore: false,
                IsZeroized: false,
                Source: "legacy-file",
                FailureCode: "FILE_MISSING"));
        }

        var ownerOnly = true;
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var mode = new FileInfo(_sourcePath).UnixFileMode;
                ownerOnly = (mode & (UnixFileMode.GroupRead |
                    UnixFileMode.GroupWrite |
                    UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead |
                    UnixFileMode.OtherWrite |
                    UnixFileMode.OtherExecute)) == 0;
            }

            using var stream = new FileStream(
                _sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var hasContent = stream.Length > 0;
            return Task.FromResult(new SecretFileLeaseStatus(
                Configured: true,
                Exists: true,
                Readable: true,
                OwnerOnly: ownerOnly,
                HasContent: hasContent,
                Available: ownerOnly && hasContent,
                IsEncryptedStore: false,
                IsZeroized: false,
                Source: "legacy-file",
                FailureCode: ownerOnly && hasContent ? null : "INVALID_PERMISSIONS_OR_CONTENT"));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult(new SecretFileLeaseStatus(
                true, true, false, ownerOnly, false, false, false, false,
                "legacy-file", "NOT_READABLE"));
        }
        catch (IOException)
        {
            return Task.FromResult(new SecretFileLeaseStatus(
                true, true, false, ownerOnly, false, false, false, false,
                "legacy-file", "NOT_READABLE"));
        }
    }

    public Task ZeroizeAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sourcePath is not null)
        {
            try
            {
                File.Delete(_sourcePath);
            }
            catch (IOException)
            {
                // Development fallback is best effort; callers still fail closed.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only bind mounts cannot be removed by the worker.
            }
        }

        return Task.CompletedTask;
    }

    public Task<SecretFileLease> MaterializeAsync(
        ReadOnlyMemory<byte> secret,
        string purpose,
        CancellationToken cancellationToken = default)
        => _materializer.MaterializeAsync(secret, purpose, cancellationToken);
}
