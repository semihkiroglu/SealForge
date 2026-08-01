using SealForge.Application.Dtos;

namespace SealForge.Application.Interfaces;

/// <summary>
/// Abstraction over worker token-status retrieval and soft-locked key counting.
/// Lives in Application so HealthWarningService can consume it without Web dependencies.
/// </summary>
public interface ITokenHealthProvider
{
    /// <summary>
    /// Returns a consolidated snapshot of token health:
    /// worker status, PIN file state, certificate thumbprint match,
    /// and soft-locked key count.
    /// </summary>
    Task<TokenHealthSnapshot> GetTokenHealthAsync();
}
