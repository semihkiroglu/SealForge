using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class InitialSetupRestoreEndpointTests
{
    [Fact]
    public async Task PostRestore_WithValidSqlFile_ReturnsOkAndMarksSetupComplete()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3, 4 }, "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        Assert.True(await InitialSetupService.IsSetupCompletedAsync(db));
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task PostRestore_WithNonSqlFile_ReturnsBadRequestWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.dump");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_file", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WithEmptyFile_ReturnsBadRequestWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var request = CreateUpload(Array.Empty<byte>(), "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_file", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WhenPostgreSqlUnavailable_ReturnsServiceUnavailableWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, databaseAvailable: false);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("database_unavailable", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WhenPgRestoreFails_ReturnsStructuredOutputAndLeavesSetupIncomplete()
    {
        var runner = new EndpointRestoreRunner
        {
            RestoreResult = new PostgresRestoreCommandResult(
                1,
                "restore stdout",
                "restore stderr")
        };
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var error = document.RootElement.GetProperty("error");
        Assert.Equal("restore_failed", error.GetProperty("code").GetString());
        Assert.Contains("restore stderr", error.GetProperty("pgRestoreOutput").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        Assert.False(await InitialSetupService.IsSetupCompletedAsync(db));
    }

    [Fact]
    public async Task PostRestore_WhenPgRestoreTimesOut_ReturnsGatewayTimeout()
    {
        var runner = new EndpointRestoreRunner { BlockUntilCancelled = true };
        using var factory = CreateFactory(runner, timeoutSeconds: 1);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var error = document.RootElement.GetProperty("error");
        Assert.Equal("restore_timeout", error.GetProperty("code").GetString());
        Assert.Equal("Timeout expired", error.GetProperty("pgRestoreOutput").GetString());
    }

    [Fact]
    public async Task PostRestore_WhileAnotherRestoreIsRunning_ReturnsConflictWithoutStartingAnotherProcess()
    {
        var runner = new EndpointRestoreRunner { BlockFirstCallUntilReleased = true };
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3 }, "first.sql");
        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6 }, "second.sql");

        var firstResponseTask = client.PostAsync("/api/setup/restore", firstRequest);
        await runner.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        HttpResponseMessage secondResponse;
        try
        {
            secondResponse = await client.PostAsync("/api/setup/restore", secondRequest);
        }
        finally
        {
            runner.ReleaseFirstCall.TrySetResult();
        }

        using (secondResponse)
        {
            Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
            Assert.Equal("restore_in_progress", await ReadErrorCodeAsync(secondResponse));
        }

        using var firstResponse = await firstResponseTask;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task PostRestore_AfterSuccessfulRestore_ReturnsConflictWithoutRestoringAgain()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner);
        using var client = factory.CreateClient();
        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");
        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6 }, "sealforge.sql");

        var firstResponse = await client.PostAsync("/api/setup/restore", firstRequest);
        var secondResponse = await client.PostAsync("/api/setup/restore", secondRequest);

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
        Assert.Equal("setup_already_completed", await ReadErrorCodeAsync(secondResponse));
        Assert.Equal(2, runner.Calls.Count);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        EndpointRestoreRunner runner,
        bool databaseAvailable = true,
        int timeoutSeconds = 300)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:SealForgeDb"] = databaseAvailable
                            ? "Host=test;Database=sealforge;Username=test;Password=test"
                            : "Host=127.0.0.1;Port=1;Database=sealforge;Username=test;Password=test;Timeout=1;Command Timeout=1;Pooling=false",
                        ["Setup:PgRestoreTimeoutSeconds"] = timeoutSeconds.ToString()
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();

                    if (databaseAvailable)
                    {
                        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                            .Options;
                        services.AddScoped(_ => new SealForgeDbContext(options));
                    }
                    else
                    {
                        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                            .UseNpgsql("Host=127.0.0.1;Port=1;Database=sealforge;Username=test;Password=test;Timeout=1;Command Timeout=1;Pooling=false")
                            .Options;
                        services.AddScoped(_ => new SealForgeDbContext(options));
                    }

                    services.RemoveAll<IPostgresRestoreCommandRunner>();
                    services.AddSingleton<IPostgresRestoreCommandRunner>(runner);
                });
            });
    }

    private static MultipartFormDataContent CreateUpload(byte[] content, string fileName)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "file", fileName);
        return form;
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("error").GetProperty("code").GetString();
    }

    private sealed class EndpointRestoreRunner : IPostgresRestoreCommandRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = new();
        public PostgresRestoreCommandResult ValidationResult { get; init; } =
            new(0, string.Empty, string.Empty);
        public PostgresRestoreCommandResult RestoreResult { get; init; } =
            new(0, string.Empty, string.Empty);
        public bool BlockUntilCancelled { get; init; }
        public bool BlockFirstCallUntilReleased { get; init; }
        public TaskCompletionSource FirstCallStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirstCall { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PostgresRestoreCommandResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Calls.Add(arguments.ToArray());
            if (BlockUntilCancelled)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            if (BlockFirstCallUntilReleased && Calls.Count == 1)
            {
                FirstCallStarted.TrySetResult();
                await ReleaseFirstCall.Task.WaitAsync(cancellationToken);
            }

            return Calls.Count == 1 ? ValidationResult : RestoreResult;
        }
    }
}
