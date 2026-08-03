using System.Net;
using System.Net.Http.Json;
using SealForge.Application.Dtos;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class WorkerTokenStatusServiceTests
{
    [Fact]
    public async Task GetStatusAsync_DeserializesWorkerResponse()
    {
        var expected = new HardwareTokenStatusResponse(
            HardwareTokenStatus.Detected,
            ModuleConfigured: true,
            ModuleAvailable: true,
            ConfigurationComplete: true,
            TokenDetected: true,
            TokenLabel: "Test token",
            TokenSerialNumber: "1234",
            TokenCertificateThumbprints: new[] { "AABB" },
            TokenCertificateThumbprint: "AABB",
            ConfiguredCertificateThumbprint: "AABB",
            CertificateThumbprintMatches: true,
            PinSecretFileConfigured: true,
            PinSecretFileExists: true,
            PinSecretFileReadable: true,
            PinSecretFileOwnerOnly: true,
            PinSecretFileHasContent: true,
            Message: "ok",
            CheckedAtUtc: DateTimeOffset.UtcNow);
        using var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(expected)
        });
        var service = new WorkerTokenStatusService(client);

        var result = await service.GetStatusAsync();

        Assert.Equal(HardwareTokenStatus.Detected, result.Status);
        Assert.Equal("Test token", result.TokenLabel);
        Assert.True(result.CertificateThumbprintMatches);
    }

    [Fact]
    public async Task GetStatusAsync_NonSuccessResponse_ReturnsUnavailableWithoutServerDetails()
    {
        using var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var service = new WorkerTokenStatusService(client);

        var result = await service.GetStatusAsync();

        Assert.Equal(HardwareTokenStatus.Unavailable, result.Status);
        Assert.True(result.IsTransportFailure);
        Assert.Contains("unexpected response", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
    {
        return new HttpClient(new StubHandler(responseFactory))
        {
            BaseAddress = new Uri("http://worker.test/")
        };
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/token-status", request.RequestUri?.AbsolutePath);
            return Task.FromResult(_responseFactory(request));
        }
    }
}
