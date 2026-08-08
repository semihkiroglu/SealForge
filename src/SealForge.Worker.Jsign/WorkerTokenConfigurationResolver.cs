using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Applies the selected token from runtime_configuration to the live worker
/// options. Explicit deployment configuration remains authoritative over DB
/// values, preserving the env/configuration > runtime_config hierarchy.
/// </summary>
public sealed class WorkerTokenConfigurationResolver
{
    private readonly JsignOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly string? _explicitModulePath;
    private readonly string? _explicitSlot;
    private readonly string? _explicitLabel;
    private readonly string? _explicitThumbprint;

    public WorkerTokenConfigurationResolver(
        JsignOptions options,
        IServiceScopeFactory scopeFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _explicitModulePath = FirstNonEmpty(
            options.Pkcs11ModulePath,
            Environment.GetEnvironmentVariable("PKCS11_MODULE"),
            Environment.GetEnvironmentVariable("Worker__Pkcs11ModulePath"));
        _explicitSlot = FirstNonEmpty(
            options.Pkcs11Slot,
            Environment.GetEnvironmentVariable("PKCS11_SLOT"),
            Environment.GetEnvironmentVariable("Worker__Pkcs11Slot"));
        _explicitLabel = FirstNonEmpty(
            options.CertificateLabel,
            Environment.GetEnvironmentVariable("WORKER_CERT_LABEL"),
            Environment.GetEnvironmentVariable("Worker__CertificateLabel"));
        _explicitThumbprint = FirstNonEmpty(
            options.CertificateThumbprint,
            Environment.GetEnvironmentVariable("WORKER_CERT_THUMBPRINT"),
            Environment.GetEnvironmentVariable("Worker__CertificateThumbprint"));
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var values = await ReadSelectionAsync(cancellationToken);

            _options.Pkcs11ModulePath = Pkcs11TokenSlotScanner.ResolveConfiguredModulePath(
                FirstConfigured(
                    _explicitModulePath,
                    ReadValue(values, TokenRuntimeConfigurationKeys.SourceLib)));
            _options.Pkcs11Slot = FirstConfigured(
                _explicitSlot,
                ReadValue(values, TokenRuntimeConfigurationKeys.SelectedSlot));
            _options.CertificateLabel = FirstConfigured(
                _explicitLabel,
                ReadValue(values, TokenRuntimeConfigurationKeys.SelectedLabel));
            _options.CertificateThumbprint = FirstConfigured(
                _explicitThumbprint,
                ReadValue(values, TokenRuntimeConfigurationKeys.SelectedThumbprint));
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> ReadSelectionAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<SealForgeDbContext>();
            if (db is null)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var values = await db.RuntimeConfigurations
                .AsNoTracking()
                .Where(configuration => TokenRuntimeConfigurationKeys.SelectionKeys.Contains(configuration.Key))
                .Select(configuration => new { configuration.Key, configuration.Value })
                .ToListAsync(cancellationToken);

            return values.ToDictionary(
                item => item.Key,
                item => item.Value,
                StringComparer.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // DB selection is optional. Keep explicit deployment settings active
            // when the worker database is unavailable.
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string? ReadValue(
        IReadOnlyDictionary<string, string> values,
        string key)
        => values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static string? FirstConfigured(string? explicitValue, string? runtimeValue)
        => string.IsNullOrWhiteSpace(explicitValue) ? runtimeValue : explicitValue;

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
