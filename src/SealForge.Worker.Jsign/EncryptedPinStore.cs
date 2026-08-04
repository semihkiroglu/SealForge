using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Configuration for the worker-owned encrypted PIN blob and RAM-backed lease
/// directory. The private RSA key is intentionally not part of this options
/// object and is never serialized or persisted by this implementation.
/// </summary>
public sealed class EncryptedPinStoreOptions
{
    public string BlobPath { get; init; } = "/var/lib/sealforge/pin/encrypted-pin.blob";

    public string LeaseDirectory { get; init; } = "/dev/shm/sealforge-leases";
}

/// <summary>
/// RSA-OAEP + AES-GCM encrypted PIN store.
///
/// The browser generates a random AES-256 key, encrypts the PIN with AES-GCM,
/// and wraps that AES key with this worker's RSA-2048 public key. AES-GCM's
/// authentication tag detects tampering; RSA-OAEP protects the wrapped key.
/// Only the public SPKI key crosses the worker boundary. The private key stays
/// in this process memory for the lifetime of the worker.
/// </summary>
public sealed class EncryptedPinStore : IEncryptedPinStore, IDisposable
{
    private const int CurrentBlobVersion = 1;
    private const int AesKeySizeBytes = 32;
    private const int GcmNonceSizeBytes = 12;
    private const int GcmTagSizeBytes = 16;
    private const int MaxBlobBytes = 128 * 1024;
    private const string SecretName = "token_pin";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly RSA _privateKey;
    private readonly string _blobPath;
    private readonly string _blobDirectory;
    private readonly SecretFileMaterializer _materializer;
    private readonly object _sync = new();
    private bool _zeroized;
    private bool _disposed;

    public EncryptedPinStore(EncryptedPinStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.BlobPath))
            throw new ArgumentException("An encrypted PIN blob path is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.LeaseDirectory))
            throw new ArgumentException("A secret lease directory is required.", nameof(options));

        _blobPath = Path.GetFullPath(options.BlobPath);
        _blobDirectory = Path.GetDirectoryName(_blobPath)
            ?? throw new ArgumentException("The encrypted PIN blob path must include a directory.", nameof(options));
        Directory.CreateDirectory(_blobDirectory);
        EnsureUnixMode(
            _blobDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        _materializer = new SecretFileMaterializer(options.LeaseDirectory);
        _privateKey = RSA.Create(2048);
        var publicKey = _privateKey.ExportSubjectPublicKeyInfo();
        var keyId = Convert.ToHexString(SHA256.HashData(publicKey))[..16];
        PublicKey = new PinPublicKeyResponse(
            KeyId: keyId,
            Algorithm: "RSA-OAEP-SHA256",
            KeySizeBits: _privateKey.KeySize,
            PublicKeySpkiBase64: Convert.ToBase64String(publicKey));
        CryptographicOperations.ZeroMemory(publicKey);
    }

    public PinPublicKeyResponse PublicKey { get; }

    public async Task StoreEncryptedBlobAsync(
        EncryptedPinBlob blob,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(blob);
        cancellationToken.ThrowIfCancellationRequested();

        ValidateEnvelope(blob);
        var plaintext = DecryptEnvelope(blob);
        try
        {
            var serialized = JsonSerializer.SerializeToUtf8Bytes(blob, JsonOptions);
            try
            {
                await WriteAtomicallyAsync(serialized, cancellationToken);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serialized);
            }

            lock (_sync)
            {
                _zeroized = false;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public async Task<SecretFileLease?> AcquireLeaseAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(secretName, SecretName, StringComparison.Ordinal))
            return null;

        if (!TryReadStoredBlob(out var blob))
            return null;

        var plaintext = DecryptEnvelope(blob);
        try
        {
            return await _materializer.MaterializeAsync(plaintext, secretName, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public async Task<SecretFileLeaseStatus> GetStatusAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(secretName, SecretName, StringComparison.Ordinal))
        {
            return new SecretFileLeaseStatus(
                false, false, false, false, false, false, true, false,
                "encrypted-blob", "UNKNOWN_SECRET");
        }

        var zeroized = false;
        lock (_sync)
        {
            zeroized = _zeroized;
        }

        if (!File.Exists(_blobPath))
        {
            return new SecretFileLeaseStatus(
                true, false, false, false, false, false, true, zeroized,
                "encrypted-blob", zeroized ? "PIN_ZEROIZED" : "BLOB_MISSING");
        }

        try
        {
            if (IsSymlink(_blobPath))
            {
                return new SecretFileLeaseStatus(
                    true, true, false, false, false, false, true, zeroized,
                    "encrypted-blob", "SYMLINK_NOT_ALLOWED");
            }

            var info = new FileInfo(_blobPath);
            var ownerOnly = IsOwnerOnly(info);
            var readable = false;
            var hasContent = info.Length > 0 && info.Length <= MaxBlobBytes;
            EncryptedPinBlob? blob = null;

            if (hasContent)
            {
                await using var stream = new FileStream(
                    _blobPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 4096,
                    options: FileOptions.SequentialScan | FileOptions.Asynchronous);
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, cancellationToken);
                readable = true;
                blob = JsonSerializer.Deserialize<EncryptedPinBlob>(memory.ToArray(), JsonOptions);
            }

            var available = ownerOnly && readable && blob is not null;
            if (available)
            {
                try
                {
                    var plaintext = DecryptEnvelope(blob!);
                    CryptographicOperations.ZeroMemory(plaintext);
                }
                catch (CryptographicException)
                {
                    available = false;
                }
                catch (FormatException)
                {
                    available = false;
                }
                catch (InvalidOperationException)
                {
                    available = false;
                }
            }

            return new SecretFileLeaseStatus(
                Configured: true,
                Exists: true,
                Readable: readable,
                OwnerOnly: ownerOnly,
                HasContent: hasContent,
                Available: available,
                IsEncryptedStore: true,
                IsZeroized: zeroized,
                Source: "encrypted-blob",
                FailureCode: available
                    ? null
                    : zeroized
                        ? "PIN_ZEROIZED"
                        : "BLOB_INVALID_OR_TAMPERED");
        }
        catch (JsonException)
        {
            return new SecretFileLeaseStatus(
                true, true, true, IsOwnerOnly(new FileInfo(_blobPath)), true, false,
                true, zeroized, "encrypted-blob", "BLOB_INVALID_OR_TAMPERED");
        }
        catch (UnauthorizedAccessException)
        {
            return new SecretFileLeaseStatus(
                true, true, false, false, false, false, true, zeroized,
                "encrypted-blob", "BLOB_NOT_READABLE");
        }
        catch (IOException)
        {
            return new SecretFileLeaseStatus(
                true, true, false, false, false, false, true, zeroized,
                "encrypted-blob", "BLOB_NOT_READABLE");
        }
    }

    public Task ZeroizeAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(secretName, SecretName, StringComparison.Ordinal))
            return Task.CompletedTask;

        try
        {
            if (File.Exists(_blobPath) && !IsSymlink(_blobPath))
                File.Delete(_blobPath);
        }
        catch (IOException)
        {
            // The next status check remains unavailable; do not expose details.
        }
        catch (UnauthorizedAccessException)
        {
            // The next status check remains unavailable; do not expose details.
        }

        lock (_sync)
        {
            _zeroized = true;
        }

        return Task.CompletedTask;
    }

    public Task<SecretFileLease> MaterializeAsync(
        ReadOnlyMemory<byte> secret,
        string purpose,
        CancellationToken cancellationToken = default)
        => _materializer.MaterializeAsync(secret, purpose, cancellationToken);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _privateKey.Dispose();
    }

    private async Task WriteAtomicallyAsync(
        byte[] serialized,
        CancellationToken cancellationToken)
    {
        if (serialized.Length > MaxBlobBytes)
            throw new InvalidOperationException("Encrypted PIN blob is too large.");

        var temporaryPath = Path.Combine(
            _blobDirectory,
            $".encrypted-pin-{Guid.NewGuid():N}.tmp");
        try
        {
            var streamOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 4096,
                Options = FileOptions.SequentialScan | FileOptions.Asynchronous
            };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                streamOptions.UnixCreateMode = UnixFileMode.UserRead;

            await using (var stream = new FileStream(temporaryPath, streamOptions))
            {
                await stream.WriteAsync(serialized, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            // Re-verify after write; belt-and-suspenders.
            EnsureUnixMode(temporaryPath, UnixFileMode.UserRead);
            if (File.Exists(_blobPath) && IsSymlink(_blobPath))
                throw new InvalidOperationException("Encrypted PIN blob symlinks are not allowed.");
            File.Move(temporaryPath, _blobPath, overwrite: true);
            EnsureUnixMode(_blobPath, UnixFileMode.UserRead);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private EncryptedPinBlob? ReadStoredBlob()
    {
        if (!File.Exists(_blobPath) || IsSymlink(_blobPath))
            return null;
        var info = new FileInfo(_blobPath);
        if (info.Length <= 0 || info.Length > MaxBlobBytes || !IsOwnerOnly(info))
            return null;

        var bytes = File.ReadAllBytes(_blobPath);
        try
        {
            return JsonSerializer.Deserialize<EncryptedPinBlob>(bytes, JsonOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private bool TryReadStoredBlob(out EncryptedPinBlob blob)
    {
        try
        {
            var candidate = ReadStoredBlob();
            if (candidate is null)
            {
                blob = null!;
                return false;
            }

            ValidateEnvelope(candidate);
            blob = candidate;
            return true;
        }
        catch (IOException)
        {
            blob = null!;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            blob = null!;
            return false;
        }
        catch (JsonException)
        {
            blob = null!;
            return false;
        }
        catch (FormatException)
        {
            blob = null!;
            return false;
        }
        catch (InvalidOperationException)
        {
            blob = null!;
            return false;
        }
        catch (CryptographicException)
        {
            blob = null!;
            return false;
        }
    }

    private void ValidateEnvelope(EncryptedPinBlob blob)
    {
        if (blob.Version != CurrentBlobVersion)
            throw new InvalidOperationException("Unsupported encrypted PIN blob version.");
        if (!string.Equals(blob.KeyId, PublicKey.KeyId, StringComparison.Ordinal))
            throw new CryptographicException("Encrypted PIN blob belongs to another worker key.");

        // Reject null/empty fields before Convert.FromBase64String so the
        // caller sees a safe ArgumentException instead of an ArgumentNullException
        // or a DecoderFallbackException that could leak through to HTTP 500.
        if (string.IsNullOrEmpty(blob.WrappedKey))
            throw new ArgumentException("Encrypted PIN blob wrapped key is required.");
        if (string.IsNullOrEmpty(blob.Nonce))
            throw new ArgumentException("Encrypted PIN blob nonce is required.");
        if (string.IsNullOrEmpty(blob.Ciphertext))
            throw new ArgumentException("Encrypted PIN blob ciphertext is required.");

        var wrappedKey = Convert.FromBase64String(blob.WrappedKey);
        var nonce = Convert.FromBase64String(blob.Nonce);
        var ciphertext = Convert.FromBase64String(blob.Ciphertext);
        try
        {
            if (wrappedKey.Length != _privateKey.KeySize / 8 ||
                nonce.Length != GcmNonceSizeBytes ||
                ciphertext.Length <= GcmTagSizeBytes)
            {
                throw new CryptographicException("Encrypted PIN blob has invalid dimensions.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappedKey);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private byte[] DecryptEnvelope(EncryptedPinBlob blob)
    {
        ValidateEnvelope(blob);
        var wrappedKey = Convert.FromBase64String(blob.WrappedKey);
        var nonce = Convert.FromBase64String(blob.Nonce);
        var ciphertextWithTag = Convert.FromBase64String(blob.Ciphertext);
        var aesKey = Array.Empty<byte>();
        var plaintext = Array.Empty<byte>();

        try
        {
            aesKey = _privateKey.Decrypt(wrappedKey, RSAEncryptionPadding.OaepSHA256);
            if (aesKey.Length != AesKeySizeBytes)
                throw new CryptographicException("Encrypted PIN blob key length is invalid.");

            var ciphertextLength = ciphertextWithTag.Length - GcmTagSizeBytes;
            plaintext = new byte[ciphertextLength];
            var ciphertext = ciphertextWithTag.AsSpan(0, ciphertextLength);
            var tag = ciphertextWithTag.AsSpan(ciphertextLength, GcmTagSizeBytes);
            using var aes = new AesGcm(aesKey, GcmTagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);

            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var pin = strictUtf8.GetString(plaintext).TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(pin))
                throw new CryptographicException("Encrypted PIN blob contains no usable PIN.");

            var normalized = Encoding.UTF8.GetBytes(pin);
            CryptographicOperations.ZeroMemory(plaintext);
            plaintext = normalized;
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappedKey);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(ciphertextWithTag);
            if (aesKey.Length > 0)
                CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    private static bool IsOwnerOnly(FileInfo info)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return true;

        var mode = info.UnixFileMode;
        return (mode & (UnixFileMode.GroupRead |
            UnixFileMode.GroupWrite |
            UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead |
            UnixFileMode.OtherWrite |
            UnixFileMode.OtherExecute)) == 0;
    }

    private static bool IsSymlink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void EnsureUnixMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        try
        {
            File.SetUnixFileMode(path, mode);
            if (new FileInfo(path).UnixFileMode != mode)
                throw new IOException("Encrypted PIN blob permissions could not be enforced.");
        }
        catch (IOException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("Encrypted PIN blob permissions could not be enforced.", ex);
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
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(EncryptedPinStore));
    }
}
