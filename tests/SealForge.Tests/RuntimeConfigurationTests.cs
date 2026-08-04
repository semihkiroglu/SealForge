using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;

namespace SealForge.Tests;

public sealed class RuntimeConfigurationTests
{
    [Fact]
    public void Catalog_contains_bounded_runtime_settings_with_required_defaults()
    {
        Assert.Equal(10, RuntimeConfigurationDefaults.Definitions.Count);
        Assert.Equal(15, RuntimeConfigurationDefaults.SessionIdleTimeoutDefaultMinutes);
        Assert.Equal(60, RuntimeConfigurationDefaults.SessionAbsoluteLifetimeDefaultMinutes);
        Assert.Equal(5, RuntimeConfigurationDefaults.MfaFreshnessWindowDefaultMinutes);
        Assert.Equal(15, RuntimeConfigurationDefaults.SweepIntervalDefaultMinutes);
        Assert.All(
            RuntimeConfigurationDefaults.Definitions.Where(definition => !definition.IsBoolean),
            definition =>
            {
                Assert.NotNull(definition.Minimum);
                Assert.NotNull(definition.Maximum);
                Assert.True(definition.Minimum <= int.Parse(definition.DefaultValue));
                Assert.True(definition.Maximum >= int.Parse(definition.DefaultValue));
            });
    }

    [Fact]
    public async Task Refresh_reads_database_values_and_falls_back_for_invalid_values()
    {
        await using var provider = BuildProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.RuntimeConfigurations.AddRange(
                new RuntimeConfiguration(RuntimeConfigurationDefaults.SessionIdleTimeoutKey, "30", isRuntimeModifiable: true),
                new RuntimeConfiguration(RuntimeConfigurationDefaults.SessionAbsoluteLifetimeKey, "not-a-number", isRuntimeModifiable: true),
                new RuntimeConfiguration(RuntimeConfigurationDefaults.DebugRetentionKey, "true", isRuntimeModifiable: true));
            await db.SaveChangesAsync();
            Assert.Equal(3, await db.RuntimeConfigurations.CountAsync());
            Assert.Equal("30", await db.RuntimeConfigurations
                .Where(configuration => configuration.Key == RuntimeConfigurationDefaults.SessionIdleTimeoutKey)
                .Select(configuration => configuration.Value)
                .SingleAsync());
        }

        var service = provider.GetRequiredService<IRuntimeConfigurationService>();
        var snapshot = await service.RefreshAsync();

        Assert.Equal(TimeSpan.FromMinutes(30), snapshot.SessionIdleTimeout);
        Assert.Equal(RuntimeConfigurationDefaults.DefaultSnapshot.SessionAbsoluteLifetime, snapshot.SessionAbsoluteLifetime);
        Assert.True(snapshot.DebugRetention);
    }

    [Fact]
    public async Task SetValue_validates_bounds_updates_snapshot_and_returns_old_new_values()
    {
        await using var provider = BuildProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        var service = provider.GetRequiredService<IRuntimeConfigurationService>();
        var change = await service.SetValueAsync(
            RuntimeConfigurationDefaults.MfaFreshnessWindowKey,
            "10");

        Assert.True(change.Changed);
        Assert.Equal("5", change.OldValue);
        Assert.Equal("10", change.NewValue);
        Assert.Equal(TimeSpan.FromMinutes(10), service.Current.MfaFreshnessWindow);

        var pinChange = await service.SetValueAsync(
            RuntimeConfigurationDefaults.PinPersistKey,
            "true");
        Assert.True(pinChange.Changed);
        Assert.False(RuntimeConfigurationDefaults.DefaultSnapshot.PinPersist);
        Assert.True(service.Current.PinPersist);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SetValueAsync(
            RuntimeConfigurationDefaults.MfaFreshnessWindowKey,
            "61"));
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var dbName = Guid.NewGuid().ToString("N");
        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase(dbName));
        services.AddSingleton<IRuntimeConfigurationService, RuntimeConfigurationService>();
        return services.BuildServiceProvider();
    }
}
