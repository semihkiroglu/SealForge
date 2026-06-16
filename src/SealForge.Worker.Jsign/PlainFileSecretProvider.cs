using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Reads a plain-text secret (e.g. PKCS#11 PIN) from a file on disk.
///
/// Security constraints:
/// - The file MUST be owner-only readable on Unix (mode 0600 or stricter).
/// - Files with group or other read permissions are rejected.
/// - Non-existent files are rejected.
/// </summary>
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
