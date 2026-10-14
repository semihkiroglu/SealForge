using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Worker.Jsign;

/// <summary>Refreshes status metadata and timestamp policy only from PostgreSQL.</summary>
public sealed class WorkerTokenConfigurationResolver(JsignOptions options, IServiceScopeFactory scopeFactory)
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var token = await db.RegisteredTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
            var timestamp = await db.RuntimeConfigurations.AsNoTracking()
                .Where(c => c.Key == RuntimeConfigurationDefaults.TimestampUrlKey).Select(c => c.Value)
                .SingleOrDefaultAsync(cancellationToken) ?? RuntimeConfigurationDefaults.DefaultSnapshot.TimestampUrl;
            options.RegisteredTokenId = token?.Id;
            options.Pkcs11ModulePath = token?.ModulePath;
            options.Pkcs11Slot = token?.SlotId.ToString(CultureInfo.InvariantCulture);
            options.TimestampUrl = Uri.TryCreate(timestamp, UriKind.Absolute, out var uri) &&
                uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo) ? timestamp : null;
        }
        catch
        {
            options.RegisteredTokenId = null;
            options.Pkcs11ModulePath = null;
            options.Pkcs11Slot = null;
            options.TimestampUrl = null;
            throw;
        }
        finally { _refreshGate.Release(); }
    }
}
