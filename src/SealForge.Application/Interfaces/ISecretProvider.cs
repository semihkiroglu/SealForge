using System.ComponentModel;

namespace SealForge.Application.Interfaces;

/// <summary>
/// LEGACY INTERFACE — do not use for new code.
///
/// Provides a raw secret (e.g. a PIN) as a plain string. This violates the
/// "raw PIN never enters any DTO" invariant. The production deployment uses
/// <see cref="ISecretFileLeaseProvider"/> and its encrypted-pin implementation
/// instead; this interface and its implementations exist only for backward
/// compatibility with existing tests.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ISecretProvider
{
    Task<SecretResult> GetSecretAsync(string secretName, CancellationToken cancellationToken = default);
}

/// <summary>
/// LEGACY — carries a raw secret string. See <see cref="ISecretProvider"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public record SecretResult(bool Success, string? Secret = null, string? Message = null);
