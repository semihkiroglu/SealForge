using System.ComponentModel;
using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// LEGACY — reads a plain-text secret (e.g. PKCS#11 PIN) from a file on disk.
///
/// SECURITY: This class returns the raw PIN in a <see cref="SecretResult"/> DTO,
/// violating the "raw PIN never enters any DTO" invariant. It is retained only
/// for backward compatibility with existing tests. Production deployments use
/// <see cref="EncryptedPinStore"/> via <see cref="ISecretFileLeaseProvider"/>
/// where the PIN never crosses the worker boundary as plaintext.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public class PlainFileSecretProvider : ISecretProvider
{
    private readonly string _secretsDirectory;

    public PlainFileSecretProvider(string secretsDirectory)
    {
        _secretsDirectory = secretsDirectory
            ?? throw new ArgumentNullException(nameof(secretsDirectory));
    }

    public async Task<SecretResult> GetSecretAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        var filePath = Path.Combine(_secretsDirectory, secretName);

        if (!File.Exists(filePath))
        {
            return new SecretResult(
                false,
                null,
                $"Secret file not found: {filePath}");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var info = new FileInfo(filePath);

            if ((info.UnixFileMode & UnixFileMode.GroupRead) == UnixFileMode.GroupRead)
            {
                return new SecretResult(
                    false,
                    null,
                    $"Secret file has group read permissions. Only owner-readable files are allowed: {filePath}");
            }

            if ((info.UnixFileMode & UnixFileMode.OtherRead) == UnixFileMode.OtherRead)
            {
                return new SecretResult(
                    false,
                    null,
                    $"Secret file has other read permissions. Only owner-readable files are allowed: {filePath}");
            }
        }

        var secret = await File.ReadAllTextAsync(filePath, cancellationToken);
        return new SecretResult(true, secret.TrimEnd('\n', '\r'), null);
    }
}
