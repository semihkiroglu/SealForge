using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Worker.Jsign;

namespace SealForge.Pkcs11Probe;

public sealed class Pkcs11ProbeMarker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 4 && string.Equals(args[0], "--status", StringComparison.Ordinal))
            return await RunStatusProbeAsync(args[1], args[2], args[3]);

        if (args.Length != 3)
            return 2;

        // args[1] is the raw PIN VALUE (never a file path — the legacy
        // plaintext token_pin file flow was removed). The probe wraps it in
        // an EncryptedPinStore so consumers exercise the production lease
        // path (encrypted blob -> short-lived RAM lease).
        using var store = CreatePinStore();
        await StorePinAsync(store, args[1]);

        var provider = new Pkcs11KeyAccessProvider(new JsignOptions
        {
            Pkcs11ModulePath = args[0],
            CertificateThumbprint = args[2]
        }, store);

        var result = await provider.SelectKeyAsync(
            new KeySelector.ThumbprintSelector(args[2]),
            CancellationToken.None);

        if (!result.Success || !string.Equals(result.KeyId, args[2], StringComparison.Ordinal))
        {
            Console.Error.WriteLine(result.Message ?? "PKCS#11 session probe failed.");
            return 1;
        }

        return 0;
    }

    private static async Task<int> RunStatusProbeAsync(
        string modulePath,
        string pinValue,
        string certificateThumbprint)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("TimestampProbe");
        using var serviceProvider = services.BuildServiceProvider();

        ISecretFileLeaseProvider leaseProvider = CreatePinStore();
        if (!string.IsNullOrWhiteSpace(pinValue))
        {
            await StorePinAsync((EncryptedPinStore)leaseProvider, pinValue);
        }

        var probe = new HardwareTokenStatusProbe(
            new JsignOptions
            {
                Pkcs11ModulePath = modulePath,
                CertificateThumbprint = string.IsNullOrWhiteSpace(certificateThumbprint)
                    ? null
                    : certificateThumbprint
            },
            new AuthenticodeVerificationOptions(),
            serviceProvider.GetRequiredService<IHttpClientFactory>(),
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            leaseProvider,
            new WorkerTokenConfigurationResolver(
                new JsignOptions { Pkcs11ModulePath = modulePath },
                serviceProvider.GetRequiredService<IServiceScopeFactory>()));

        var status = await probe.GetStatusAsync();
        Console.WriteLine(JsonSerializer.Serialize(
            status,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return 0;
    }

    private static EncryptedPinStore CreatePinStore()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sealforge-probe-{Guid.NewGuid():N}");
        return new EncryptedPinStore(new EncryptedPinStoreOptions
        {
            BlobPath = Path.Combine(root, "pin", "encrypted-pin.blob"),
            LeaseDirectory = Path.Combine(root, "leases")
        });
    }

    private static async Task StorePinAsync(EncryptedPinStore store, string pin)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(store.PublicKey.PublicKeySpkiBase64),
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
            var blob = new EncryptedPinBlob(
                store.PublicKey.KeyId,
                Convert.ToBase64String(rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256)),
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(authenticatedCiphertext));
            await store.StoreEncryptedBlobAsync(blob, CancellationToken.None);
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
}
