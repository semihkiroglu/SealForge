using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;

namespace SealForge.Tests;

/// <summary>
/// Integration tests exercising the REST API through the real HTTP pipeline,
/// using WebApplicationFactory{Program} with InMemory EF Core database.
/// </summary>
public class ApiIntegrationTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _plaintextKey;
    private static readonly InMemoryDatabaseRoot _dbRoot = new();

    public ApiIntegrationTests()
    {
        // Generate a unique database name per test class instance.
        var dbName = Guid.NewGuid().ToString("N");

        // Create shared InMemory options so seed data is visible to
        // both the seed scope and the request pipeline scope.
        var inMemoryOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(dbName, _dbRoot)
            .Options;

        // Generate the API key BEFORE building the factory
        _plaintextKey = "sf_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var prefix = _plaintextKey[..10];
        // Use production ApiKeyHasher (HMACSHA256 with production salt) so the
        // handler's validation matches. TestApiKeyHasher uses a different salt.
        var hasher = new ApiKeyHasher();
        var hash = hasher.Hash(_plaintextKey);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Replace SealForgeDbContext with InMemory-backed instance.
                    // This bypasses the Npgsql AddDbContext registration and
                    // avoids multi-provider conflicts.
                    services.AddScoped<SealForgeDbContext>(_ =>
                        new SealForgeDbContext(inMemoryOptions));

                    // Override rate limiter to permissive values
                    var rateDesc = services.SingleOrDefault(
                        d => d.ServiceType == typeof(IApiClientRateLimiter));
                    if (rateDesc != null)
                        services.Remove(rateDesc);
                    services.AddSingleton<IApiClientRateLimiter>(
                        new TestPermissiveRateLimiter());

                    // Remove retention hosted service
                    var retentionHosted = services
                        .Where(d => d.ServiceType == typeof(IHostedService) &&
                                    d.ImplementationType?.Name.Contains("ArtifactRetentionService") == true)
                        .ToList();
                    foreach (var desc in retentionHosted)
                        services.Remove(desc);
                });
            });

        // Seed an enabled ApiClient into the InMemory database.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.Database.EnsureCreated();
            db.ApiClients.Add(new ApiClient("integration-test-client", prefix, hash));
            db.SaveChanges();
        }
    }

    public void Dispose() => _factory?.Dispose();

    [Fact]
    public async Task ApiStatus_WithoutApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithInvalidApiKey_ReturnsUnauthorized()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "sf_" + new string('z', 62));
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ApiStatus_WithValidApiKey_ReturnsNotFoundForUnknownJob()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _plaintextKey);
        var response = await client.GetAsync("/api/v1/signing-jobs/" + Guid.NewGuid());

        // Authenticated request reaches the protected endpoint and returns
        // NotFound (404) for a nonexistent job ID.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

internal class TestPermissiveRateLimiter : IApiClientRateLimiter
{
    public bool IsAllowed(Guid clientId) => true;
    public void Reset(Guid clientId) { }
}
