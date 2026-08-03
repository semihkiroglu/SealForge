using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.Dtos;
using SealForge.Web.HealthChecks;

namespace SealForge.Tests;

public sealed class WorkerTokenHealthCheckTests
{
    [Fact]
    public async Task CheckHealthAsync_StructuredWorkerPayload_ExposesComponentData()
    {
        var status = HardwareTokenStatusResponse.Unavailable("PKCS#11 module initialization failed.") with
        {
            ModuleConfigured = true,
            ConfigurationComplete = true,
            Pkcs11Module = new Pkcs11ModuleStatus(
                Pkcs11ModuleState.PresentButNotLoadable,
                Pkcs11ModuleFailureCode.InitializationFailed,
                "PKCS#11 module initialization failed."),
            Token = new HardwareTokenDetails(
                HardwareTokenState.NotQueried,
                null,
                null,
                "PKCS#11 module initialization failed."),
            CertificateThumbprintConfigured = true,
            SigningReadiness = new SigningReadinessStatus(
                SigningReadinessState.Blocked,
                "PKCS11_MODULE_MISSING_UNLOADABLE",
                "PKCS#11 module initialization failed.")
        };
        using var client = new HttpClient(new StubHandler(status));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:StatusApiUrl"] = "http://worker.test/"
            })
            .Build();
        var check = new WorkerTokenHealthCheck(new StubHttpClientFactory(client), configuration);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        var module = Assert.IsType<Dictionary<string, object>>(result.Data["pkcs11Module"]);
        Assert.Equal("PresentButNotLoadable", module["state"]);
        Assert.Equal("InitializationFailed", module["failureCode"]);
        Assert.Equal("PKCS#11 module initialization failed.", module["reason"]);

        var token = Assert.IsType<Dictionary<string, object>>(result.Data["token"]);
        Assert.Equal("NotQueried", token["state"]);
        Assert.Equal("PKCS#11 module initialization failed.", token["reason"]);

        Assert.True((bool)result.Data["certificateThumbprintConfigured"]);
        var readiness = Assert.IsType<Dictionary<string, object>>(result.Data["signingReadiness"]);
        Assert.Equal("Blocked", readiness["state"]);
        Assert.Equal("PKCS11_MODULE_MISSING_UNLOADABLE", readiness["reasonCode"]);
    }

    [Fact]
    public async Task CheckHealthAsync_OldWorkerPayload_DoesNotSynthesizeStructuredData()
    {
        const string oldWorkerPayload = """
            {
              "status": "Detected",
              "moduleConfigured": true,
              "moduleAvailable": true,
              "configurationComplete": true,
              "tokenDetected": true,
              "tokenLabel": "Test token",
              "tokenSerialNumber": "1234",
              "tokenCertificateThumbprints": [],
              "tokenCertificateThumbprint": null,
              "configuredCertificateThumbprint": "AABB",
              "certificateThumbprintMatches": true,
              "pinSecretFileConfigured": true,
              "pinSecretFileExists": true,
              "pinSecretFileReadable": true,
              "pinSecretFileOwnerOnly": true,
              "pinSecretFileHasContent": true,
              "message": "ok",
              "checkedAtUtc": "2026-08-03T12:00:00+00:00",
              "pinConfigured": true,
              "toolsReady": true,
              "tools": {
                "jsignAvailable": true,
                "verificationAvailable": true
              },
              "timestampReachable": true,
              "timestampUrl": null,
              "signingCertificate": null,
              "lockedInstances": []
            }
            """;
        using var client = new HttpClient(new RawPayloadHandler(oldWorkerPayload));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:StatusApiUrl"] = "http://worker.test/"
            })
            .Build();
        var check = new WorkerTokenHealthCheck(new StubHttpClientFactory(client), configuration);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.DoesNotContain("pkcs11Module", result.Data.Keys);
        Assert.DoesNotContain("token", result.Data.Keys);
        Assert.DoesNotContain("certificateThumbprintConfigured", result.Data.Keys);
        Assert.DoesNotContain("signingReadiness", result.Data.Keys);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public StubHttpClientFactory(HttpClient client)
        {
            _client = client;
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HardwareTokenStatusResponse _status;

        public StubHandler(HardwareTokenStatusResponse status)
        {
            _status = status;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/token-status", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(_status)
            });
        }
    }

    private sealed class RawPayloadHandler : HttpMessageHandler
    {
        private readonly string _payload;

        public RawPayloadHandler(string payload)
        {
            _payload = payload;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/token-status", request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_payload, Encoding.UTF8, "application/json")
            });
        }
    }
}
