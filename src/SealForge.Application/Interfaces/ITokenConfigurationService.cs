using SealForge.Application.Dtos;

namespace SealForge.Application.Interfaces;

/// <summary>One physical registration in V1; every certificate is inventoried without a default.</summary>
public sealed record TokenRegistration(Guid Id, ulong SlotId, string TokenLabel, string SourceLib,
    string TokenSerial, string TokenManufacturer, IReadOnlyList<TokenCertificateInfo> Certificates);

public sealed record TokenConfigurationResult(bool Succeeded, string? Error = null)
{
    public static TokenConfigurationResult Success() => new(true);
    public static TokenConfigurationResult Failure(string error) => new(false, error);
}

public interface ITokenConfigurationService
{
    Task<TokenRegistration?> GetRegistrationAsync(CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> RegisterAsync(TokenSlotInfo token, CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> RemoveAsync(CancellationToken cancellationToken = default);
}
