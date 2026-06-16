namespace SealForge.Application.Interfaces;

public abstract record KeySelector
{
    public sealed record ThumbprintSelector(string Thumbprint) : KeySelector;

    public sealed record SubjectContainsSelector(string SubjectPattern) : KeySelector;
}

public interface IKeyAccessProvider
{
    Task<KeyAccessResult> SelectKeyAsync(KeySelector selector, CancellationToken cancellationToken = default);
}

public record KeyAccessResult(bool Success, string? KeyId = null, string? Message = null);
