using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SealForge.Domain.Entities;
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
        Assert.Contains("Sign in to your account", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Initial Setup", content, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("environment", "IntegrationTest");

                var dataProtectionPath = Path.Combine(
                    Path.GetTempPath(),
                    "sealforge-login-access-dp-" + Guid.NewGuid().ToString("N"));
                var artifactStoragePath = Path.Combine(
                    Path.GetTempPath(),
                    "sealforge-login-access-artifacts-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dataProtectionPath);
                Directory.CreateDirectory(artifactStoragePath);
                builder.UseSetting("HealthChecks:DataProtectionKeysPath", dataProtectionPath);
                builder.UseSetting("HealthChecks:ArtifactStoragePath", artifactStoragePath);

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();

                    var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                        .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                        .Options;
                    services.AddScoped(_ => new SealForgeDbContext(options));
                });
            });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        db.AuthRealms.Add(new AuthRealm("local", "Local Realm", isBuiltIn: true));
        db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "TRUE"));
        db.SaveChanges();

        return factory;
    }
}
