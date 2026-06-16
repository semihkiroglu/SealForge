namespace SealForge.Application.Interfaces;

public interface ISecretProvider
{
    Task<SecretResult> GetSecretAsync(string secretName, CancellationToken cancellationToken = default);
}

public record SecretResult(bool Success, string? Secret = null, string? Message = null);
