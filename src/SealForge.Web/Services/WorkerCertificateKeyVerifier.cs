using System.Net.Http.Json;
using System.Text.Json;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;

namespace SealForge.Web.Services;

/// <summary>Checks a certificate/key pair through the authenticated worker, never through browser metadata.</summary>
public sealed class WorkerCertificateKeyVerifier(HttpClient client) : ICertificateKeyVerifier
{
    public async Task<KeyAccessResult> VerifyAsync(SigningTarget target, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await client.PostAsJsonAsync("api/v1/certificates/validate", target, cancellationToken);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<KeyAccessResult>(cancellationToken: cancellationToken)
                    ?? new(false, Message: "Certificate key validation returned no result.");
        }
        catch (HttpRequestException) { }
        catch (JsonException) { }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        return new(false, Message: "Certificate key validation is unavailable. Provision the encrypted token PIN and retry.");
    }
}
