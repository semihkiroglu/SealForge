using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Development-only composition that prefers the encrypted store and falls back
/// to the legacy file adapter when no encrypted blob is present. Production
/// registration does not enable this adapter.
/// </summary>
public sealed class FallbackSecretFileLeaseProvider : ISecretFileLeaseProvider
{
    private readonly ISecretFileLeaseProvider _encrypted;
    private readonly ISecretFileLeaseProvider _legacy;

    public FallbackSecretFileLeaseProvider(
        ISecretFileLeaseProvider encrypted,
        ISecretFileLeaseProvider legacy)
    {
        _encrypted = encrypted ?? throw new ArgumentNullException(nameof(encrypted));
        _legacy = legacy ?? throw new ArgumentNullException(nameof(legacy));
    }

    public async Task<SecretFileLease?> AcquireLeaseAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        var lease = await _encrypted.AcquireLeaseAsync(secretName, cancellationToken);
        if (lease is not null)
            return lease;

        // Only fall back to the legacy provider when the encrypted blob is
        // genuinely absent (never written) — not when the store has been
        // zeroized or the existing blob is tampered. Zeroized/tampered
        // means the operator intentionally removed the secret or the blob
        // is corrupt; silently falling back to a legacy file that may
        // contain a different PIN would create a security inconsistency.
        var status = await _encrypted.GetStatusAsync(secretName, cancellationToken);
        if (!status.IsZeroized && status.FailureCode == "BLOB_MISSING")
            return await _legacy.AcquireLeaseAsync(secretName, cancellationToken);

        return null;
    }

    public async Task<SecretFileLeaseStatus> GetStatusAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        var encryptedStatus = await _encrypted.GetStatusAsync(secretName, cancellationToken);
        if (encryptedStatus.Available || encryptedStatus.Exists || encryptedStatus.IsZeroized)
            return encryptedStatus;

        return await _legacy.GetStatusAsync(secretName, cancellationToken);
    }

    public async Task ZeroizeAsync(
        string secretName,
        CancellationToken cancellationToken = default)
    {
        await _encrypted.ZeroizeAsync(secretName, cancellationToken);
        await _legacy.ZeroizeAsync(secretName, cancellationToken);
    }

    public Task<SecretFileLease> MaterializeAsync(
        ReadOnlyMemory<byte> secret,
        string purpose,
        CancellationToken cancellationToken = default)
        => _encrypted.MaterializeAsync(secret, purpose, cancellationToken);
}
