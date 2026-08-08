using SealForge.Application.Dtos;

namespace SealForge.Application.Interfaces;

/// <summary>
/// Runtime configuration keys owned by the Admin Tokens surface.
/// </summary>
public static class TokenRuntimeConfigurationKeys
{
    public const string SelectedSlot = "token.selected_slot";
    public const string SelectedLabel = "token.selected_label";
    public const string SelectedThumbprint = "token.selected_thumbprint";
    public const string SourceLib = "token.source_lib";

    public static IReadOnlyList<string> SelectionKeys { get; } =
    [
        SelectedSlot,
        SelectedLabel,
        SelectedThumbprint,
        SourceLib
    ];
}

/// <summary>
/// Sanitized token selection persisted by the Admin Tokens page.
/// </summary>
public sealed record TokenSelection(
    ulong SlotId,
    string? TokenLabel,
    string? CertificateLabel,
    string? CertificateThumbprint,
    string SourceLib);

public sealed record TokenConfigurationResult(
    bool Succeeded,
    string? Error = null)
{
    public static TokenConfigurationResult Success() => new(true);

    public static TokenConfigurationResult Failure(string error) => new(false, error);
}

public interface ITokenConfigurationService
{
    Task<TokenSelection?> GetSelectionAsync(CancellationToken cancellationToken = default);

    Task<TokenConfigurationResult> SaveSelectionAsync(
        TokenSlotInfo token,
        CancellationToken cancellationToken = default);

    Task<TokenConfigurationResult> ClearSelectionAsync(
        CancellationToken cancellationToken = default);
}
