using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class Pkcs11UiTokenSelectionTests
{
    private const string SelectedThumbprint = "0123456789ABCDEF0123456789ABCDEF01234567";

    [Theory]
    [InlineData("")]
    [InlineData("AABBCCDDEEFF0011223344556677889900AABBCC")]
    public void RuntimeSelection_TakesPrecedenceOverStartupSelector(string startupThumbprint)
    {
        var result = Pkcs11KeyAccessProvider.ResolveEffectiveThumbprint(
            new KeySelector.ThumbprintSelector(startupThumbprint),
            SelectedThumbprint);

        Assert.Equal(SelectedThumbprint, result);
    }

    [Fact]
    public void NoSelectedThumbprint_FailsClosed()
    {
        Assert.Null(Pkcs11KeyAccessProvider.ResolveEffectiveThumbprint(
            new KeySelector.ThumbprintSelector(string.Empty), null));

        Assert.Null(Pkcs11KeyAccessProvider.ResolveEffectiveThumbprint(
            new KeySelector.SubjectContainsSelector("SealForge"), SelectedThumbprint));
    }

    [Fact]
    public void ExplicitThumbprint_RemainsAvailableToNonRuntimeCallers()
    {
        Assert.Equal(SelectedThumbprint, Pkcs11KeyAccessProvider.ResolveEffectiveThumbprint(
            new KeySelector.ThumbprintSelector(SelectedThumbprint), null));
    }

    [Fact]
    public async Task AdminSelectedThumbprint_IsResolvedFromRuntimeConfiguration()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sf-ui-token-test-{Guid.NewGuid():N}");
        var missingModule = Path.Combine(root, "missing-pkcs11.so");
        var services = new ServiceCollection();
        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"token-ui-selection-{Guid.NewGuid():N}"));

        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.RuntimeConfigurations.AddRange(
                new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedSlot, "0"),
                new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedLabel, "TEST_CERT"),
                new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedThumbprint, SelectedThumbprint),
                new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SourceLib, missingModule));
            await db.SaveChangesAsync();
        }

        var options = new JsignOptions();
        var resolver = new WorkerTokenConfigurationResolver(
            options, provider.GetRequiredService<IServiceScopeFactory>());

        await resolver.RefreshAsync();

        Assert.Equal(SelectedThumbprint, options.CertificateThumbprint);
        Assert.Equal(SelectedThumbprint, Pkcs11KeyAccessProvider.ResolveEffectiveThumbprint(
            new KeySelector.ThumbprintSelector(string.Empty), options.CertificateThumbprint));

        // The empty startup selector must pass key-selection validation after
        // the Admin selection is loaded. A deliberately missing module makes
        // the next failure deterministic without contacting a physical token.
        Assert.Equal(missingModule, options.Pkcs11ModulePath);

        try
        {
            using var pinStore = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root, "pin", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root, "leases")
            });

            var keyAccess = new Pkcs11KeyAccessProvider(options, pinStore, resolver);
            var result = await keyAccess.SelectKeyAsync(new KeySelector.ThumbprintSelector(string.Empty));

            Assert.False(result.Success);
            Assert.Contains("PKCS#11 module is unavailable", result.Message ?? string.Empty);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
