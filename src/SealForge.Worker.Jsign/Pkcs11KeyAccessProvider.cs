using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// PKCS#11 key access provider. At foundation level, key selection is
/// validated but no real PKCS#11 session is opened.
///
/// Rules:
/// - SubjectContains selectors are REJECTED — only explicit thumbprint
///   selection is allowed for V1.
/// - Thumbprint selectors are accepted and stored for later use.
/// </summary>
public class Pkcs11KeyAccessProvider : IKeyAccessProvider
{
    public Task<KeyAccessResult> SelectKeyAsync(
        KeySelector selector,
        CancellationToken cancellationToken = default)
    {
        switch (selector)
        {
            case KeySelector.ThumbprintSelector ts:
                return Task.FromResult(new KeyAccessResult(
                    true,
                    ts.Thumbprint,
                    $"Key selected by thumbprint: {ts.Thumbprint}"));

            case KeySelector.SubjectContainsSelector scs:
                return Task.FromResult(new KeyAccessResult(
                    false,
                    null,
                    $"Subject-based selection is not allowed. Use explicit thumbprint selection instead. Subject pattern: {scs.SubjectPattern}"));

            default:
                return Task.FromResult(new KeyAccessResult(
                    false,
                    null,
                    $"Unsupported key selector type: {selector.GetType().Name}"));
        }
    }
}
