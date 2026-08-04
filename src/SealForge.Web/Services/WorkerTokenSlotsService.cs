using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SealForge.Application.Dtos;

namespace SealForge.Web.Services;

/// <summary>
/// Reads the worker's internal multi-library token inventory for the Admin
/// Tokens page. The worker endpoint is never exposed to the browser directly.
/// </summary>
public sealed class WorkerTokenSlotsService
{
    private const string SlotsPath = "api/v1/token-slots";
    private readonly HttpClient _httpClient;

    public WorkerTokenSlotsService(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<TokenSlotsQueryResult> GetSlotsAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(SlotsPath, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return TokenSlotsQueryResult.Failure(
                    "Signing worker token inventory returned an unexpected response.");
            }

            var result = await response.Content.ReadFromJsonAsync<TokenSlotsResponse>(
                cancellationToken: cancellationToken);
            return result is null
                ? TokenSlotsQueryResult.Failure("Signing worker returned an empty token inventory.")
                : TokenSlotsQueryResult.Success(result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TokenSlotsQueryResult.Failure("Signing worker token inventory timed out.");
        }
        catch (HttpRequestException)
        {
            return TokenSlotsQueryResult.Failure("Signing worker token inventory is unavailable.");
        }
        catch (JsonException)
        {
            return TokenSlotsQueryResult.Failure("Signing worker returned an invalid token inventory.");
        }
    }
}

public sealed record TokenSlotsQueryResult(
    bool Succeeded,
    TokenSlotsResponse? Response,
    string? Error)
{
    public static TokenSlotsQueryResult Success(TokenSlotsResponse response) =>
        new(true, response, null);

    public static TokenSlotsQueryResult Failure(string error) =>
        new(false, null, error);
}
