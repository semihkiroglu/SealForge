#pragma warning disable CS8618

using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SealForge.Application.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// Health Check Endpoint Integration Tests
// ══════════════════════════════════════════════════════════════

public class HealthEndpointIntegrationTests
{
    [Fact]
    public async Task PublicHealthEndpoint_ReturnsHealthyStatus()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.NotNull(json["status"]);
        Assert.NotNull(json["timestamp"]);

        // MUST NOT leak component details
        Assert.Null(json["components"]);
        Assert.Null(json["totalDurationMs"]);
        Assert.Null(json["data"]);
    }

    [Fact]
    public async Task PublicHealthEndpoint_WhenUnhealthy_Returns503()
    {
        using var factory = CreateFactory(overallStatus: HealthCheckStatus.Unhealthy);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("unhealthy", json["status"]!.ToString());
        Assert.NotNull(json["timestamp"]);
        Assert.Null(json["components"]); // MUST NOT leak
    }

    [Fact]
    public async Task PublicHealthEndpoint_WhenDegraded_Returns200()
    {
        using var factory = CreateFactory(overallStatus: HealthCheckStatus.Degraded);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("degraded", json["status"]!.ToString());
    }

    [Fact]
    public async Task AdminHealthEndpoint_Unauthenticated_ReturnsRedirect()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/admin/health/status");

        // Unauthenticated: should redirect to login (302) or return 401
        Assert.True(
            response.StatusCode == HttpStatusCode.Redirect ||
            response.StatusCode == HttpStatusCode.Unauthorized,
            $"Expected 302 or 401, got {response.StatusCode}");
    }

    [Fact]
    public async Task AdminHealthEndpoint_AuthenticatedAdmin_ReturnsFullReport()
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/health/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        // Admin endpoint MUST include full report
        Assert.NotNull(json["status"]);
        Assert.NotNull(json["timestamp"]);
        Assert.NotNull(json["totalDurationMs"]);
        Assert.NotNull(json["components"]);

        var components = json["components"]!.AsArray();
        Assert.NotNull(components);
        Assert.NotEmpty(components);
    }

    [Fact]
    public async Task AdminHealthEndpoint_ReturnsComponentsWithRequiredFields()
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/health/status");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        var components = json["components"]!.AsArray();
        foreach (var component in components)
        {
            Assert.NotNull(component!["name"]);
            Assert.NotNull(component["status"]);
            Assert.NotNull(component["durationMs"]);
            Assert.NotNull(component["description"]);
            // Data field is optional (JsonIgnore WhenWritingNull)
        }
    }

    [Fact]
    public async Task PublicHealthEndpoint_ResponseContentType_IsJson()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    // ── Factory helpers ───────────────────────────────────────────

    private static WebApplicationFactory<Program> CreateFactory(
        HealthCheckStatus overallStatus = HealthCheckStatus.Healthy)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Remove PostgreSQL — use InMemory
                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();
                    services.AddDbContext<SealForgeDbContext>(options =>
                        options.UseInMemoryDatabase($"health-ep-{Guid.NewGuid():N}"));

                    // Remove real health checks, register stubs
                    services.RemoveAll<IHealthCheck>();
                    services.RemoveAll<IHealthCheckService>();

                    services.AddScoped<IHealthCheck>(_ =>
                        new StubHealthCheck("TestComponent", overallStatus, "Test check result"));

                    services.AddScoped<IHealthCheckService, HealthCheckService>();

                    // Stub TLS metadata (needed for DI in some components)
                    services.RemoveAll<ITlsCertificateMetadataService>();
                    services.AddSingleton<ITlsCertificateMetadataService>(new StubTlsMetadataService());

                    // Stub audit service (avoids DB write dependency)
                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, StubAuditService>();

                    // Add test auth handler for admin endpoint
                    services.AddAuthentication(TestAdminAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, TestAdminAuthHandler>(
                            TestAdminAuthHandler.SchemeName, _ => { });
                    services.PostConfigure<AuthorizationOptions>(options =>
                    {
                        options.AddPolicy(AuthConstants.InteractiveAdminPolicy, policy =>
                        {
                            policy.AuthenticationSchemes.Clear();
                            policy.AuthenticationSchemes.Add(TestAdminAuthHandler.SchemeName);
                            policy.RequireAuthenticatedUser();
                            policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive);
                            policy.RequireClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue);
                            policy.RequireClaim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue);
                            policy.RequireRole("InteractiveUser");
                        });
                    });
                });
            });
    }

    private static HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAdminAuthHandler.TestAuthHeader, "1");
        return client;
    }

    // ── Stub implementations ──────────────────────────────────────

    private sealed class StubHealthCheck : IHealthCheck
    {
        private readonly HealthCheckStatus _status;
        private readonly string _description;

        public string Name { get; }

        public StubHealthCheck(string name, HealthCheckStatus status, string description)
        {
            Name = name;
            _status = status;
            _description = description;
        }

        public Task<HealthCheckEntry> CheckAsync(CancellationToken ct = default)
        {
            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = _status,
                DurationMs = 5,
                Description = _description,
                Data = new Dictionary<string, object?>
                {
                    ["sample"] = "data"
                }
            });
        }
    }

    private sealed class StubTlsMetadataService : ITlsCertificateMetadataService
    {
        public void Observe(TlsCertificateMetadata metadata) { }
        public TlsCertificateMetadataStatus GetStatus() => new() { };
    }

    private sealed class StubAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordAccessAsync(AccessRecord record, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestAdminAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "HealthEndpointTestAuth";
        public const string TestAuthHeader = "X-Test-Admin-Auth";

        public TestAdminAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            // Only authenticate when the test header is present — otherwise return NoResult
            // so the request flows as unauthenticated.
            if (!Request.Headers.TryGetValue(TestAuthHeader, out _))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AdminUserIdClaim, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive),
                new Claim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue),
                new Claim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue),
                new Claim(ClaimTypes.Role, "InteractiveUser")
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(principal, SchemeName)));
        }
    }
}
