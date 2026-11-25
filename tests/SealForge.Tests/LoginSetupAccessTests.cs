using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

public sealed class LoginSetupAccessTests
{
    [Fact]
    public async Task LoginPage_IsReachable_WhenSetupCompletedMarkerExists()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/login");
        var content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("sf-login-card", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Initial Setup", content, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var dbName = Guid.NewGuid().ToString("N");

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("environment", "IntegrationTest");

                var dataProtectionPath = Path.Combine(
                    Path.GetTempPath(),
                    "sealforge-login-access-dp-" + dbName);
                var artifactStoragePath = Path.Combine(
                    Path.GetTempPath(),
                    "sealforge-login-access-artifacts-" + dbName);
                Directory.CreateDirectory(dataProtectionPath);
                Directory.CreateDirectory(artifactStoragePath);
                builder.UseSetting("HealthChecks:DataProtectionKeysPath", dataProtectionPath);
                builder.UseSetting("HealthChecks:ArtifactStoragePath", artifactStoragePath);

                builder.ConfigureServices(services =>
                {
                    // Remove all EF Core provider extensions (Npgsql) before switching to InMemory.
                    var efExtensions = services
                        .Where(d => d.ServiceType.FullName != null &&
                                    d.ServiceType.FullName.Contains("DbContextOptionsExtension"))
                        .ToList();
                    foreach (var ext in efExtensions)
                        services.Remove(ext);

                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();

                    var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                        .UseInMemoryDatabase(dbName)
                        .Options;

                    // Register DbContext directly — avoids EF Core provider conflict
                    // with Npgsql that AddDbContext<SealForgeDbContext> triggers.
                    services.AddScoped(_ => new SealForgeDbContext(options));

                    // Also register IDbContextFactory — Login.razor now injects this
                    // instead of SealForgeDbContext directly.
                    services.AddSingleton<IDbContextFactory<SealForgeDbContext>>(
                        new InMemoryDbContextFactory(options, dbName));
                });
            });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        db.AuthRealms.Add(new AuthRealm("Local Realm", AuthRealmProviderType.Local));
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "TRUE"));
        db.SaveChanges();

        return factory;
    }

    /// <summary>
    /// Simple IDbContextFactory that creates fresh InMemory DbContext instances
    /// sharing the same database name so they see each other's data.
    /// </summary>
    private sealed class InMemoryDbContextFactory : IDbContextFactory<SealForgeDbContext>
    {
        private readonly DbContextOptions<SealForgeDbContext> _options;
        private readonly string _dbName;

        public InMemoryDbContextFactory(DbContextOptions<SealForgeDbContext> options, string dbName)
        {
            _options = options;
            _dbName = dbName;
        }

        public SealForgeDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                .UseInMemoryDatabase(_dbName)
                .Options;
            return new SealForgeDbContext(options);
        }
    }
}
