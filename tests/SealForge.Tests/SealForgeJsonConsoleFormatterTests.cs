using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using SealForge.Infrastructure.Logging;
using SealForge.Web.Middleware;

namespace SealForge.Tests;

public sealed class SealForgeJsonConsoleFormatterTests
{
    [Fact]
    public void Formatter_WritesStableJsonContractWithStructuredProperties()
    {
        var formatter = new SealForgeJsonConsoleFormatter(
            new StaticOptionsMonitor<ConsoleFormatterOptions>(new ConsoleFormatterOptions
            {
                IncludeScopes = true
            }));
        var scopeProvider = new LoggerExternalScopeProvider();
        using var scope = scopeProvider.Push(new Dictionary<string, object?>
        {
            ["correlationId"] = "request-123"
        });

        var exception = new InvalidOperationException("boom");
        var state = new[]
        {
            new KeyValuePair<string, object?>("JobId", 42),
            new KeyValuePair<string, object?>("{OriginalFormat}", "Job {JobId} failed")
        };
        var entry = new LogEntry<KeyValuePair<string, object?>[]>(
            LogLevel.Error,
            "SealForge.Tests.Sample",
            new EventId(42, "Sample"),
            state,
            exception,
            (values, _) => $"Job {values[0].Value} failed");
        var writer = new StringWriter();

        formatter.Write(in entry, scopeProvider, writer);

        using var document = JsonDocument.Parse(writer.ToString());
        var root = document.RootElement;
        Assert.Equal("Error", root.GetProperty("level").GetString());
        Assert.Equal("request-123", root.GetProperty("correlationId").GetString());
        Assert.Equal("SealForge.Tests.Sample", root.GetProperty("sourceContext").GetString());
        Assert.Equal("Job 42 failed", root.GetProperty("message").GetString());
        Assert.Contains("InvalidOperationException", root.GetProperty("exception").GetString());
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("timestamp").GetString(), out _));
        Assert.Equal(42, root.GetProperty("properties").GetProperty("JobId").GetInt32());
    }

    [Fact]
    public async Task CorrelationMiddleware_AssignsFreshIdAndScopesRequestLogs()
    {
        var logger = new CapturingLogger<CorrelationIdMiddleware>();
        string? observedItem = null;
        var middleware = new CorrelationIdMiddleware(
            context =>
            {
                observedItem = context.Items[CorrelationIdMiddleware.ItemKey]?.ToString();
                return Task.CompletedTask;
            },
            logger);
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/health";

        await middleware.InvokeAsync(context);

        var responseCorrelationId = context.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString();
        Assert.True(Guid.TryParseExact(responseCorrelationId, "N", out _));
        Assert.Equal(responseCorrelationId, observedItem);
        Assert.Contains(logger.Scopes, scope =>
            scope is IEnumerable<KeyValuePair<string, object?>> values &&
            values.Any(pair => pair.Key == "correlationId" &&
                               string.Equals(pair.Value?.ToString(), responseCorrelationId, StringComparison.Ordinal)));
        Assert.Contains(LogLevel.Information, logger.LogLevels);
    }

    [Fact]
    public void ComposeFiles_UseRotatingJsonFileLogDriver()
    {
        var repoRoot = FindRepoRoot();
        foreach (var fileName in new[] { "docker-compose.yml", "docker-compose.prod.yml" })
        {
            var content = File.ReadAllText(Path.Combine(repoRoot, fileName));
            Assert.Contains("driver: \"json-file\"", content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("max-size: \"10m\"", content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("max-file: \"3\"", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "SealForge.Web")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate SealForge repository root.");
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<object?> Scopes { get; } = new();
        public List<LogLevel> LogLevels { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            Scopes.Add(state);
            return NoopDisposable.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            LogLevels.Add(logLevel);
        }
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable OnChange(Action<T, string?> listener) => NoopDisposable.Instance;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static NoopDisposable Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
