using System.Security.Cryptography;
using System.Text;
using SealForge.Application.Dtos;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class EncryptedPinStoreTests
{
    [Fact]
    public async Task StoreAndAcquire_UsesAuthenticatedEncryptedBlobAndDeletesLease()
    {
        var root = Directory.CreateTempSubdirectory("sealforge-pin-test-");
        try
        {
            var blobPath = Path.Combine(root.FullName, "pin", "encrypted-pin.blob");
            var leaseDirectory = Path.Combine(root.FullName, "leases");
            using var store = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = blobPath,
                LeaseDirectory = leaseDirectory
            });
            var expectedPin = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var blob = Encrypt(store.PublicKey, expectedPin);

            await store.StoreEncryptedBlobAsync(blob);

            Assert.True(File.Exists(blobPath));
            var storedBlobBytes = await File.ReadAllBytesAsync(blobPath);
            Assert.DoesNotContain(expectedPin, Encoding.UTF8.GetString(storedBlobBytes));
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var mode = File.GetUnixFileMode(blobPath);
                Assert.Equal(UnixFileMode.UserRead, mode &
                    (UnixFileMode.UserRead | UnixFileMode.UserWrite |
                     UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                     UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
            }

            var status = await store.GetStatusAsync("token_pin");
            Assert.True(status.Available);
            Assert.True(status.IsEncryptedStore);
            Assert.False(status.IsZeroized);

            var lease = await store.AcquireLeaseAsync("token_pin");
            Assert.NotNull(lease);
            Assert.True(File.Exists(lease!.FilePath));
            Assert.Equal(expectedPin, await File.ReadAllTextAsync(lease.FilePath));
            await lease.DisposeAsync();
            Assert.False(File.Exists(lease.FilePath));

            await store.ZeroizeAsync("token_pin");
            Assert.False(File.Exists(blobPath));
            var zeroized = await store.GetStatusAsync("token_pin");
            Assert.True(zeroized.IsZeroized);
            Assert.False(zeroized.Available);
        }
        finally
        {
            TryDeleteDirectory(root.FullName);
        }
    }

    [Fact]
    public async Task TamperedCiphertext_IsRejectedWithoutExposingPlaintext()
    {
        var root = Directory.CreateTempSubdirectory("sealforge-pin-tamper-");
        try
        {
            using var store = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root.FullName, "pin", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root.FullName, "leases")
            });
            var blob = Encrypt(
                store.PublicKey,
                Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            var ciphertext = Convert.FromBase64String(blob.Ciphertext);
            ciphertext[^1] ^= 0x01;
            var tampered = blob with
            {
                Ciphertext = Convert.ToBase64String(ciphertext)
            };

            await Assert.ThrowsAnyAsync<CryptographicException>(
                () => store.StoreEncryptedBlobAsync(tampered));
            var status = await store.GetStatusAsync("token_pin");
            Assert.False(status.Available);
            Assert.Equal("BLOB_MISSING", status.FailureCode);
        }
        finally
        {
            TryDeleteDirectory(root.FullName);
        }
    }

    [Fact]
    public async Task BlobEncryptedForAnotherWorkerKey_IsUnavailable()
    {
        var root = Directory.CreateTempSubdirectory("sealforge-pin-key-");
        try
        {
            using var original = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root.FullName, "original", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root.FullName, "original-leases")
            });
            var blob = Encrypt(
                original.PublicKey,
                Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            await original.StoreEncryptedBlobAsync(blob);

            using var restarted = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root.FullName, "original", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root.FullName, "restarted-leases")
            });
            var status = await restarted.GetStatusAsync("token_pin");

            Assert.False(status.Available);
            Assert.Equal("BLOB_INVALID_OR_TAMPERED", status.FailureCode);
            Assert.Null(await restarted.AcquireLeaseAsync("token_pin"));
        }
        finally
        {
            TryDeleteDirectory(root.FullName);
        }
    }

    [Fact]
    public async Task ZeroizedStore_PreventsJsignFromStarting()
    {
        var root = Directory.CreateTempSubdirectory("sealforge-pin-sign-");
        try
        {
            using var store = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root.FullName, "pin", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root.FullName, "leases")
            });
            await store.StoreEncryptedBlobAsync(
                Encrypt(store.PublicKey, Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));
            await store.ZeroizeAsync("token_pin");

            var options = new JsignOptions
            {
                ExecutablePath = "/bin/true",
                Pkcs11ModulePath = "/bin/true",
                CertificateThumbprint = "AABBCC",
                TimestampUrl = "https://tsa.invalid/"
            };
            var tool = new JsignSigningTool(options, new JsignCommandBuilder(), store);
            var result = await tool.SignAsync(
                Path.Combine(root.FullName, "artifact.exe"),
                SealForge.Domain.Enums.ArtifactType.Exe);

            Assert.False(result.Success);
            Assert.Contains("PIN secret provider", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDirectory(root.FullName);
        }
    }
    private static EncryptedPinBlob Encrypt(PinPublicKeyResponse publicKey, string pin)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(publicKey.PublicKeySpkiBase64),
            out _);

        var aesKey = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(pin);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(aesKey, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
            var authenticatedCiphertext = new byte[ciphertext.Length + tag.Length];
            Buffer.BlockCopy(ciphertext, 0, authenticatedCiphertext, 0, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, authenticatedCiphertext, ciphertext.Length, tag.Length);
            return new EncryptedPinBlob(
                publicKey.KeyId,
                Convert.ToBase64String(rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256)),
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(authenticatedCiphertext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Test cleanup only.
        }
    }
}
