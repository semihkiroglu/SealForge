using SealForge.Application.Dtos;

namespace SealForge.Application.Interfaces;

/// <summary>
/// Worker-owned encrypted PIN store. Consumers receive only a public key,
/// sanitized status, or a short-lived file lease.
/// </summary>
public interface IEncryptedPinStore : ISecretFileLeaseProvider
{
    PinPublicKeyResponse PublicKey { get; }

    Task StoreEncryptedBlobAsync(
        EncryptedPinBlob blob,
        CancellationToken cancellationToken = default);
}
