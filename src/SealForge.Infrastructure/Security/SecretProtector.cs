using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace SealForge.Infrastructure.Security;

/// <summary>
/// File-based secret protector using AES-256-GCM.
/// The encryption key is read from a file path provided at construction.
/// Set failOnMissingKey=true in production to fail closed instead of falling back to a dev key.
/// </summary>
public class FileBasedSecretProtector : ISecretProtector
{
    private readonly byte[] _key;
    private readonly ILogger? _logger;

    public FileBasedSecretProtector(string keyFilePath, ILogger<FileBasedSecretProtector>? logger = null, bool failOnMissingKey = false)
    {
        _logger = logger;

        if (string.IsNullOrWhiteSpace(keyFilePath))
            throw new ArgumentNullException(nameof(keyFilePath));

        if (File.Exists(keyFilePath))
        {
            var keyMaterial = File.ReadAllBytes(keyFilePath);
            _key = keyMaterial.Length >= 32
                ? keyMaterial[..32]
                : DeriveKey(keyMaterial);
            _logger?.LogInformation("SecretProtector initialized from key file: {Path}", keyFilePath);
        }
        else if (failOnMissingKey)
        {
            throw new InvalidOperationException(
                $"SecretProtector key file not found at {keyFilePath}. " +
                "The SecretProtector key is required in production. " +
                "Generate it with: openssl rand -out secrets/sealforge_protector_key 32");
        }
        else
        {
            // Development fallback: derive from machine+user context
            _logger?.LogWarning(
                "SecretProtector key file not found at {Path}. Using development fallback key — NOT secure for production.",
                keyFilePath);
            var fallback = Environment.MachineName + Environment.UserName + "SealForgeV1DevKey";
            _key = DeriveKey(System.Text.Encoding.UTF8.GetBytes(fallback));
        }
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return plaintext;

        var plainBytes = System.Text.Encoding.UTF8.GetBytes(plaintext);

        // Generate a random nonce (12 bytes for GCM)
        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);

        // Encrypt
        var ciphertext = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plainBytes, ciphertext, tag);

        // Combine: nonce + tag + ciphertext, then base64
        var combined = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, combined, nonce.Length + tag.Length, ciphertext.Length);

        return Convert.ToBase64String(combined);
    }

    public string Unprotect(string protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue))
            return protectedValue;

        var combined = Convert.FromBase64String(protectedValue);

        // Extract: nonce (12) + tag (16) + ciphertext (rest)
        var nonce = new byte[12];
        var tag = new byte[16];
        var ciphertext = new byte[combined.Length - 28];

        Buffer.BlockCopy(combined, 0, nonce, 0, 12);
        Buffer.BlockCopy(combined, 12, tag, 0, 16);
        Buffer.BlockCopy(combined, 28, ciphertext, 0, ciphertext.Length);

        var plainBytes = new byte[ciphertext.Length];

        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, ciphertext, tag, plainBytes);

        return System.Text.Encoding.UTF8.GetString(plainBytes);
    }

    private static byte[] DeriveKey(byte[] sourceMaterial)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        return sha256.ComputeHash(sourceMaterial);
    }
}
