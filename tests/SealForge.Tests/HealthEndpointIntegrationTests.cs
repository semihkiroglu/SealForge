using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

public sealed class HealthEndpointIntegrationTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly WebApplicationFactory<Program> _factory;

    public HealthEndpointIntegrationTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "sealforge-health-" + Guid.NewGuid().ToString("N"));
        var dataProtectionPath = Path.Combine(_tempDirectory, "dataprotection");
        var artifactPath = Path.Combine(_tempDirectory, "artifacts");
        var databaseName = "HealthEndpoint-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(dataProtectionPath);
        Directory.CreateDirectory(artifactPath);

        var dbOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("HealthChecks:DataProtectionKeysPath", dataProtectionPath);
                builder.UseSetting("HealthChecks:ArtifactStoragePath", artifactPath);

                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["HealthChecks:DataProtectionKeysPath"] = dataProtectionPath,
                        ["HealthChecks:ArtifactStoragePath"] = artifactPath,
                        ["HealthChecks:DiskDegradedUsageThreshold"] = "0.90"
                    });
                });

                builder.ConfigureServices(services =>
                {
                    var contextDescriptors = services
                        .Where(descriptor =>
                            descriptor.ServiceType == typeof(SealForgeDbContext) ||
                            descriptor.ServiceType == typeof(DbContextOptions<SealForgeDbContext>) ||
                            descriptor.ServiceType == typeof(DbContextOptions))
                        .ToList();
                    foreach (var descriptor in contextDescriptors)
                        services.Remove(descriptor);

                    services.AddScoped<SealForgeDbContext>(_ =>
                        new SealForgeDbContext(dbOptions));

                    var retentionHostedServices = services
                        .Where(descriptor =>
                            descriptor.ServiceType == typeof(IHostedService) &&
                            (descriptor.ImplementationType?.Name.Contains("ArtifactRetentionService") == true ||
                             descriptor.ImplementationFactory is not null))
                        .ToList();
                    foreach (var descriptor in retentionHostedServices)
                        services.Remove(descriptor);
                });
            });
    }

    [Fact]
    public async Task HealthEndpoint_IsPublic_AndReturnsDetailedComponentArray()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("Healthy", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("duration").GetDouble() >= 0);

        var components = root.GetProperty("components");
        Assert.Equal(JsonValueKind.Array, components.ValueKind);
        foreach (var componentName in new[] { "postgres", "worker", "disk-space", "tls_certificate" })
        {
            var component = components.EnumerateArray().Single(item =>
                string.Equals(item.GetProperty("name").GetString(), componentName, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(component.GetProperty("status").GetString()));
            Assert.True(component.GetProperty("duration").GetDouble() >= 0);
            Assert.True(component.TryGetProperty("data", out _));
        }
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }
}
