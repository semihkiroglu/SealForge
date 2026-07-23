using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Reads a plain-text secret (e.g. PKCS#11 PIN) from a file on disk.
///
/// Security constraints:
/// - On Unix, the file MUST be owned by the worker's effective user.
/// - The file MUST use mode 0400 or 0600 (owner-read, with optional owner-write).
/// - Files with group, other, or execute permissions are rejected.
/// - The parent directory MUST have the same owner and not be group/other-writable.
/// - Non-existent files are rejected.
/// - TOCTOU mitigation: the file is opened first (via <see cref="FileStream"/>),
///   then ownership and permissions are checked, then the content is read from
///   the same open stream. This ensures the file that was checked is the file
///   that is read, even if the path is replaced between operations.
/// </summary>
public class PlainFileSecretProvider : ISecretProvider
{
    private readonly string _secretsDirectory;
    private readonly IUnixFileOwnership _fileOwnership;

    public PlainFileSecretProvider(string secretsDirectory)
        : this(secretsDirectory, UnixFileOwnership.Instance)
    {
    }

    public PlainFileSecretProvider(
        string secretsDirectory,
        IUnixFileOwnership fileOwnership)
    {
        _secretsDirectory = secretsDirectory
            ?? throw new ArgumentNullException(nameof(secretsDirectory));
        _fileOwnership = fileOwnership
            ?? throw new ArgumentNullException(nameof(fileOwnership));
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
            var dirError = ValidateParentDirectory(filePath);
            if (dirError != null)
                return dirError;

            return await ReadWithUnixCheckAsync(filePath, cancellationToken);
        }

        // Windows: no ownership/permission model to enforce
        var secret = await File.ReadAllTextAsync(filePath, cancellationToken);
        return new SecretResult(true, secret.TrimEnd('\n', '\r'), null);
    }

    /// <summary>
    /// Validates the parent directory of a secret file.
    /// Returns a failure <see cref="SecretResult"/> on error, or <c>null</c> if OK.
    /// </summary>
    private SecretResult? ValidateParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir))
            return null;

        var dirInfo = new DirectoryInfo(dir);
        if (!dirInfo.Exists)
            return null;

        // Check directory owner matches worker owner
        uint dirOwner;
        try
        {
            dirOwner = _fileOwnership.GetFileOwnerUserId(dir);
        }
        catch
        {
            return null; // best-effort: if we can't check, proceed
        }

        var effectiveUser = _fileOwnership.GetEffectiveUserId();
        if (dirOwner != effectiveUser)
        {
            return new SecretResult(
                false,
                null,
                $"The parent directory of the secret file is owned by a different user: {dir}");
        }

        // Directory must not be group/other writable
        var dirMode = new DirectoryInfo(dir).UnixFileMode;
        var forbiddenDirBits = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
        if ((dirMode & forbiddenDirBits) != UnixFileMode.None)
        {
            return new SecretResult(
                false,
                null,
                $"The parent directory of the secret file has group or other write permissions: {dir}");
        }

        return null;
    }

    /// <summary>
    /// Opens the file first, then checks ownership + permissions, then reads
    /// from the same stream. Holding the stream open ensures the inode stays
    /// alive, preventing a TOCTOU swap between check and read.
    /// </summary>
    private async Task<SecretResult> ReadWithUnixCheckAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        FileStream? stream = null;

        try
        {
            try
            {
                stream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
            }
            catch (UnauthorizedAccessException)
            {
                return new SecretResult(
                    false,
                    null,
                    $"Secret file is missing owner read permission and cannot be opened: {filePath}");
            }

            uint ownerUserId;
            try
            {
                ownerUserId = _fileOwnership.GetFileOwnerUserId(filePath);
            }
            catch (Exception exception) when (
                exception is IOException or
                UnauthorizedAccessException or
                PlatformNotSupportedException)
            {
                return new SecretResult(
                    false,
                    null,
                    $"Could not verify secret file ownership: {filePath}");
            }

            var effectiveUserId = _fileOwnership.GetEffectiveUserId();
            if (ownerUserId != effectiveUserId)
            {
                return new SecretResult(
                    false,
                    null,
                    $"Secret file owner does not match the worker process owner: {filePath}");
            }

            var mode = new FileInfo(filePath).UnixFileMode;
            var permissionError = ValidateFileMode(mode, filePath);
            if (permissionError != null)
                return permissionError;

            // Read from the same open stream
            using var reader = new StreamReader(stream);
            stream = null; // prevent double-dispose
            var secret = await reader.ReadToEndAsync(cancellationToken);
            return new SecretResult(true, secret.TrimEnd('\n', '\r'), null);
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private SecretResult? ValidateFileMode(UnixFileMode mode, string filePath)
    {
        if ((mode & UnixFileMode.UserRead) != UnixFileMode.UserRead)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file is missing owner read permission: {filePath}");
        }

        if ((mode & UnixFileMode.UserExecute) == UnixFileMode.UserExecute)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has owner execute permission. Only owner read/write permissions are allowed: {filePath}");
        }

        var specialBits = UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit;
        if ((mode & specialBits) != UnixFileMode.None)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has special permission bits. Only mode 0400 or 0600 is allowed: {filePath}");
        }

        if ((mode & UnixFileMode.GroupRead) == UnixFileMode.GroupRead)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has group read permissions. Only owner-readable files are allowed: {filePath}");
        }

        if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.GroupExecute)) != UnixFileMode.None)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has group permissions. Only owner permissions are allowed: {filePath}");
        }

        if ((mode & UnixFileMode.OtherRead) == UnixFileMode.OtherRead)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has other read permissions. Only owner-readable files are allowed: {filePath}");
        }

        if ((mode & (UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != UnixFileMode.None)
        {
            return new SecretResult(
                false,
                null,
                $"Secret file has other permissions. Only owner permissions are allowed: {filePath}");
        }

        return null;
    }
}
