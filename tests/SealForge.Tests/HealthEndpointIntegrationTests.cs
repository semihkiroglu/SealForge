using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Domain.Entities;

namespace SealForge.Tests;

/// <summary>
/// Integration tests for health endpoints. Tests both the public minimal
/// endpoint (GET /health) and the authenticated detailed endpoint
/// (GET /admin/api/health).
/// </summary>
public class HealthEndpointIntegrationTests
{
    // ── Public /health tests ───────────────────────────────────

    [Fact]
    public async Task PublicGetAllHealthy_Returns200AndHealthyStatus()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", json["status"]!.ToString());
        // Public endpoint must NOT expose components/duration
        Assert.Null(json["components"]);
        Assert.Null(json["duration"]);
    }

    [Fact]
    public async Task PublicGetAllHealthy_JsonHasOnlyStatus()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        // Only "status" field — no component details
        Assert.Single(json.AsObject());
        Assert.NotNull(json["status"]);
    }

    [Fact]
    public async Task PublicResponseContentType_IsJson()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task PublicSingleDegraded_Returns200AndDegraded()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        Assert.Equal("Degraded", json["status"]!.ToString());
    }

    [Fact]
    public async Task PublicSingleUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        Assert.Equal("Unhealthy", json["status"]!.ToString());
    }

    [Fact]
    public async Task PublicWorkerUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["worker"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task PublicDiskSpaceUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["disk-space"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task PublicTlsCertificateUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["tls_certificate"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task PublicAllUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Unhealthy,
            ["worker"] = HealthStatus.Unhealthy,
            ["disk-space"] = HealthStatus.Unhealthy,
            ["tls_certificate"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        Assert.Equal("Unhealthy", json["status"]!.ToString());
    }

    [Fact]
    public async Task PublicMixedDegradedAndUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Degraded,
            ["disk-space"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        Assert.Equal("Unhealthy", json["status"]!.ToString());
    }

    // ── Authenticated /admin/api/health tests ──────────────────

    [Fact]
    public async Task AdminHealth_Unauthenticated_Returns401()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/admin/api/health");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminHealth_AuthenticatedAdmin_ReturnsDetailedJson()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        // Top-level fields
        Assert.NotNull(json["status"]);
        Assert.NotNull(json["duration"]);
        Assert.NotNull(json["components"]);

        // Must contain all four components
        var components = json["components"]!.AsArray();
        Assert.Equal(4, components.Count);
        var names = components.Select(c => c!["name"]!.ToString()).ToHashSet();
        Assert.Contains("postgres", names);
        Assert.Contains("worker", names);
        Assert.Contains("disk-space", names);
        Assert.Contains("tls_certificate", names);

        // Each component has full details
        foreach (var component in components)
        {
            Assert.NotNull(component!["status"]);
            Assert.NotNull(component!["description"]);
            Assert.True(component!["duration"]!.GetValue<double>() >= 0);
        }
    }

    [Fact]
    public async Task AdminHealth_AllComponentsHealthy()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/api/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        foreach (var component in json["components"]!.AsArray())
        {
            Assert.Equal("Healthy", component!["status"]!.ToString());
        }
    }

    [Fact]
    public async Task AdminHealth_ComponentDataIsPresent()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/api/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        foreach (var component in json["components"]!.AsArray())
        {
            Assert.NotNull(component!["description"]);
            var description = component!["description"]!.ToString();
            Assert.False(string.IsNullOrWhiteSpace(description),
                $"Component '{component["name"]}' has empty description");
            Assert.NotNull(component!["data"]);
        }
    }

    [Fact]
    public async Task AdminHealth_ReflectsUnhealthyComponents()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Unhealthy,
            ["tls_certificate"] = HealthStatus.Unhealthy,
        });
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Unhealthy", json["status"]!.ToString());
        var components = json["components"]!.AsArray();

        // Unhealthy components are reflected
        Assert.Equal("Unhealthy",
            components.Single(c => c!["name"]!.ToString() == "postgres")!["status"]!.ToString());
        Assert.Equal("Unhealthy",
            components.Single(c => c!["name"]!.ToString() == "tls_certificate")!["status"]!.ToString());
        // Healthy components remain healthy
        Assert.Equal("Healthy",
            components.Single(c => c!["name"]!.ToString() == "worker")!["status"]!.ToString());
        Assert.Equal("Healthy",
            components.Single(c => c!["name"]!.ToString() == "disk-space")!["status"]!.ToString());
    }

    // ── Factory helper ─────────────────────────────────────────────

    private static WebApplicationFactory<Program> CreateFactory(
        bool allHealthy = false,
        Dictionary<string, HealthStatus>? componentStatuses = null)
    {
        componentStatuses ??= new Dictionary<string, HealthStatus>();

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("environment", "IntegrationTest");

                var tempDpPath = Path.Combine(Path.GetTempPath(), "sf-health-dp-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDpPath);
                builder.UseSetting("HealthChecks:DataProtectionKeysPath", tempDpPath);

                builder.ConfigureServices(services =>
                {
                    // ── Use InMemory database so tests don't need PostgreSQL ──
                    services.RemoveAll<SealForgeDbContext>();
                    var dbOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
                        .UseInMemoryDatabase($"health-test-{Guid.NewGuid():N}")
                        .Options;
                    services.AddScoped(_ => new SealForgeDbContext(dbOptions));

                    // ── Stub TLS metadata service ─────────────────
                    services.RemoveAll<ITlsCertificateMetadataService>();
                    services.AddSingleton<ITlsCertificateMetadataService>(
                        new StubTlsMetadataService());

                    // ── Stub audit service ────────────────────────
                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, StubAuditService>();

                    // ── Replace health checks with stubs ──────────
                    services.RemoveAll<IHealthCheck>();
                    services.PostConfigure<HealthCheckServiceOptions>(options =>
                    {
                        options.Registrations.Clear();
                        foreach (var name in new[] { "postgres", "worker", "disk-space", "tls_certificate" })
                        {
                            var status = allHealthy
                                ? HealthStatus.Healthy
                                : componentStatuses.GetValueOrDefault(name, HealthStatus.Healthy);
                            var description = allHealthy
                                ? $"{name} OK"
                                : $"Simulated {status} for {name}";

                            options.Registrations.Add(new HealthCheckRegistration(
                                name,
                                sp => new StubHealthCheck(name, status, description),
                                failureStatus: null,
                                tags: null));
                        }
                    });

                    // ── Test auth for authenticated endpoint ──────
                    services.AddAuthentication(HealthTestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, HealthTestAuthHandler>(
                            HealthTestAuthHandler.SchemeName, _ => { });

                    services.PostConfigure<AuthorizationOptions>(options =>
                    {
                        options.AddPolicy(AuthConstants.InteractiveAdminPolicy, policy =>
                        {
                            policy.AuthenticationSchemes.Add(HealthTestAuthHandler.SchemeName);
                            policy.RequireAuthenticatedUser();
                            policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive);
                            policy.RequireClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue);
                            policy.RequireClaim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue);
                            policy.RequireRole("InteractiveUser");
                        });
                    });
                });
            });

        // Seed setup-complete data so SetupRedirectMiddleware passes through.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.AuthRealms.Add(new AuthRealm("local", "Local Realm", isBuiltIn: true));
            db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "TRUE"));
            db.SaveChanges();
        }

        return factory;
    }

    private static HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(HealthTestAuthHandler.HeaderName, "1");
        return client;
    }

    // ── Stub implementations ──────────────────────────────────────

    private sealed class StubHealthCheck : IHealthCheck
    {
        private readonly HealthStatus _status;
        private readonly string _description;

        public StubHealthCheck(string name, HealthStatus status, string description)
        {
            _status = status;
            _description = description;
        }

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new HealthCheckResult(
                _status,
                _description,
                data: new Dictionary<string, object>
                {
                    ["stub"] = true
                }));
        }
    }

    private sealed class StubTlsMetadataService : ITlsCertificateMetadataService
    {
        public void Observe(TlsCertificateMetadata metadata) { }
        public TlsCertificateMetadataStatus GetStatus() => new()
        {
            CachedMetadata = new TlsCertificateMetadata
            {
                Mode = "HTTPS",
                Subject = "CN=test",
                Issuer = "CN=CA",
                NotBefore = "2025-01-01T00:00:00Z",
                NotAfter = "2027-01-01T00:00:00Z",
                FingerprintSha256 = "AA:BB",
                SanMatchesPublicUrl = true,
                SelfSigned = false
            },
            FingerprintChanged = false,
            ExpiryWarning = false
        };
    }

    private sealed class StubAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordAccessAsync(AccessRecord record, CancellationToken ct = default) => Task.CompletedTask;
    }

    // ── Test auth handler ─────────────────────────────────────────

    private sealed class HealthTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "HealthTestAuth";
        public const string HeaderName = "X-Test-Health-Auth";

        public HealthTestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey(HeaderName))
                return Task.FromResult(AuthenticateResult.NoResult());

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(CreatePrincipal(), SchemeName)));
        }

        public static ClaimsPrincipal CreatePrincipal()
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AdminUserIdClaim, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive),
                new Claim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue),
                new Claim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue),
                new Claim(ClaimTypes.Role, "InteractiveUser")
            };
            return new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        }
    }
}
