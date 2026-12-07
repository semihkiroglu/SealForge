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

    /// <summary>
    /// Decrypts a caller-supplied encrypted PIN into a short-lived lease without
    /// reading or changing the active PIN blob. Used by migration preview only.
    /// </summary>
    Task<SecretFileLease> MaterializeEncryptedBlobAsync(
        EncryptedPinBlob blob,
        string purpose,
        CancellationToken cancellationToken = default);

    /// <summary>Validates and stages a PIN blob without activating it.</summary>
    Task PrepareEncryptedBlobAsync(
        EncryptedPinBlob blob,
        CancellationToken cancellationToken = default);

    /// <summary>Atomically publishes a staged PIN blob.</summary>
    Task ActivatePreparedBlobAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Removes a staged PIN blob without touching the active blob.</summary>
    Task DiscardPreparedBlobAsync(
        CancellationToken cancellationToken = default);
}
