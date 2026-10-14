using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SealForge.Application;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Database-backed runtime configuration provider with safe in-process fallbacks.
/// The latest valid snapshot is shared by request, circuit, and worker consumers.
/// </summary>
public sealed class RuntimeConfigurationService : IRuntimeConfigurationService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RuntimeConfigurationService> _logger;
    private RuntimeConfigurationSnapshot _current = RuntimeConfigurationDefaults.DefaultSnapshot;

    public RuntimeConfigurationService(
        IServiceScopeFactory scopeFactory,
        ILogger<RuntimeConfigurationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public RuntimeConfigurationSnapshot Current => Volatile.Read(ref _current);

    public async Task<RuntimeConfigurationSnapshot> RefreshAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetService<SealForgeDbContext>();
            if (db is null)
            {
                _logger.LogDebug("Runtime configuration database context is not registered; using the current snapshot.");
                return Current;
            }

            var rows = await db.RuntimeConfigurations
                .AsNoTracking()
                .ToListAsync(cancellationToken);
            var snapshot = BuildSnapshot(rows);
            Volatile.Write(ref _current, snapshot);
            return snapshot;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Runtime configuration refresh failed; retaining the last valid snapshot.");
            return Current;
        }
    }

    public async Task<RuntimeConfigurationChange> SetValueAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        var definition = RuntimeConfigurationDefaults.GetDefinition(key);
        var normalizedValue = NormalizeValue(definition, value);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var row = await db.RuntimeConfigurations
            .FirstOrDefaultAsync(configuration => configuration.Key == definition.Key, cancellationToken);

        var oldValue = row?.Value ?? definition.DefaultValue;
        if (row is null)
        {
            row = new RuntimeConfiguration(
                definition.Key,
                normalizedValue,
                definition.Description,
                isRuntimeModifiable: true);
            db.RuntimeConfigurations.Add(row);
        }
        else
        {
            if (!row.IsRuntimeModifiable)
            {
                throw new InvalidOperationException($"Runtime configuration '{definition.Key}' is not modifiable.");
            }

            row.SetValue(normalizedValue);
        }

        await db.SaveChangesAsync(cancellationToken);
        await RefreshAsync(cancellationToken);

        return new RuntimeConfigurationChange(
            definition.Key,
            oldValue,
            normalizedValue,
            !string.Equals(oldValue, normalizedValue, StringComparison.Ordinal));
    }

    private static RuntimeConfigurationSnapshot BuildSnapshot(
        IReadOnlyCollection<RuntimeConfiguration> rows)
    {
        var values = rows
            .GroupBy(row => row.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);

        // Canonical keys only: legacy alias rows are ignored rather than read.
        string? Read(string canonicalKey)
            => values.TryGetValue(canonicalKey, out var value) ? value : null;

        var defaults = RuntimeConfigurationDefaults.DefaultSnapshot;
        return new RuntimeConfigurationSnapshot(
            DebugRetention: ParseBoolean(Read(RuntimeConfigurationDefaults.DebugRetentionKey), defaults.DebugRetention),
            PinPersist: ParseBoolean(Read(RuntimeConfigurationDefaults.PinPersistKey), defaults.PinPersist),
            NeverDownloadedTtl: ParseMinutes(
                Read(RuntimeConfigurationDefaults.NeverDownloadedTtlKey),
                defaults.NeverDownloadedTtl,
                RuntimeConfigurationDefaults.NeverDownloadedTtlMinimumMinutes,
                RuntimeConfigurationDefaults.NeverDownloadedTtlMaximumMinutes),
            PostDownloadTtl: ParseMinutes(
                Read(RuntimeConfigurationDefaults.PostDownloadTtlKey),
                defaults.PostDownloadTtl,
                RuntimeConfigurationDefaults.PostDownloadTtlMinimumMinutes,
                RuntimeConfigurationDefaults.PostDownloadTtlMaximumMinutes),
            FailedInputTtl: ParseMinutes(
                Read(RuntimeConfigurationDefaults.FailedInputTtlKey),
                defaults.FailedInputTtl,
                RuntimeConfigurationDefaults.FailedInputTtlMinimumMinutes,
                RuntimeConfigurationDefaults.FailedInputTtlMaximumMinutes),
            PerJobPostDownloadExpiry: ParseMinutes(
                Read(RuntimeConfigurationDefaults.PerJobPostDownloadExpiryKey),
                defaults.PerJobPostDownloadExpiry,
                RuntimeConfigurationDefaults.PerJobPostDownloadExpiryMinimumMinutes,
                RuntimeConfigurationDefaults.PerJobPostDownloadExpiryMaximumMinutes),
            SweepInterval: ParseMinutes(
                Read(RuntimeConfigurationDefaults.SweepIntervalKey),
                defaults.SweepInterval,
                RuntimeConfigurationDefaults.SweepIntervalMinimumMinutes,
                RuntimeConfigurationDefaults.SweepIntervalMaximumMinutes),
            SessionIdleTimeout: ParseMinutes(
                Read(RuntimeConfigurationDefaults.SessionIdleTimeoutKey),
                defaults.SessionIdleTimeout,
                RuntimeConfigurationDefaults.SessionIdleTimeoutMinimumMinutes,
                RuntimeConfigurationDefaults.SessionIdleTimeoutMaximumMinutes),
            SessionAbsoluteLifetime: ParseMinutes(
                Read(RuntimeConfigurationDefaults.SessionAbsoluteLifetimeKey),
                defaults.SessionAbsoluteLifetime,
                RuntimeConfigurationDefaults.SessionAbsoluteLifetimeMinimumMinutes,
                RuntimeConfigurationDefaults.SessionAbsoluteLifetimeMaximumMinutes),
            MfaFreshnessWindow: ParseMinutes(
                Read(RuntimeConfigurationDefaults.MfaFreshnessWindowKey),
                defaults.MfaFreshnessWindow,
                RuntimeConfigurationDefaults.MfaFreshnessWindowMinimumMinutes,
                RuntimeConfigurationDefaults.MfaFreshnessWindowMaximumMinutes),
            TimestampUrl: Read(RuntimeConfigurationDefaults.TimestampUrlKey) ?? defaults.TimestampUrl,
            Pkcs11Modules: Read(RuntimeConfigurationDefaults.Pkcs11ModulesKey) ?? defaults.Pkcs11Modules);
    }

    private static string NormalizeValue(RuntimeConfigurationDefinition definition, string value)
    {
        if (definition.IsBoolean)
        {
            if (!bool.TryParse(value.Trim(), out var booleanValue))
            {
                throw new ArgumentException($"'{definition.Key}' must be a boolean.", nameof(value));
            }

            return booleanValue ? "true" : "false";
        }

        if (definition.IsText)
        {
            return NormalizeTextValue(definition, value);
        }

        if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
            definition.Minimum is null ||
            definition.Maximum is null ||
            minutes < definition.Minimum.Value ||
            minutes > definition.Maximum.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"'{definition.Key}' must be between {definition.Minimum} and {definition.Maximum} minutes.");
        }

        return minutes.ToString(CultureInfo.InvariantCulture);
    }

    private static string NormalizeTextValue(RuntimeConfigurationDefinition definition, string value)
    {
        var text = definition.Key == RuntimeConfigurationDefaults.Pkcs11ModulesKey
            ? value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim()
            : value.Trim();

        if (definition.MaximumLength is not null && text.Length > definition.MaximumLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"'{definition.Key}' must be at most {definition.MaximumLength} characters.");
        }

        return definition.Key switch
        {
            RuntimeConfigurationDefaults.TimestampUrlKey => NormalizeTimestampUrl(text),
            RuntimeConfigurationDefaults.Pkcs11ModulesKey => NormalizePkcs11Modules(text),
            _ => text
        };
    }

    private static string NormalizeTimestampUrl(string text)
    {
        // Empty disables timestamping (development only); the default is a real URL.
        if (text.Length == 0)
        {
            return text;
        }

        if (text.Any(char.IsControl) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException(
                $"'{RuntimeConfigurationDefaults.TimestampUrlKey}' must be an absolute http(s) URL without user information.",
                nameof(text));
        }

        return text;
    }

    private static string NormalizePkcs11Modules(string text)
    {
        var modules = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var module = line.Trim();
            if (module.Length == 0)
            {
                continue;
            }

            if (!module.StartsWith('/') ||
                !module.EndsWith(".so", StringComparison.Ordinal) ||
                module.Any(character => character is '\'' or '"' || char.IsControl(character)))
            {
                throw new ArgumentException(
                    $"'{RuntimeConfigurationDefaults.Pkcs11ModulesKey}' entries must be absolute Linux .so paths without quotes or control characters.",
                    nameof(text));
            }

            modules.Add(module);
        }

        return string.Join('\n', modules);
    }

    private static bool ParseBoolean(string? value, bool fallback)
        => bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static TimeSpan ParseMinutes(
        string? value,
        TimeSpan fallback,
        int minimumMinutes,
        int maximumMinutes)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
           minutes >= minimumMinutes &&
           minutes <= maximumMinutes
            ? TimeSpan.FromMinutes(minutes)
            : fallback;
}
