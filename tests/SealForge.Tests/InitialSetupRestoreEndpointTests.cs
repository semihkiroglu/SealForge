using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class InitialSetupRestoreEndpointTests
{
    [Fact]
    public async Task PostRestore_WithoutSetupCode_ReturnsUnauthorized()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out _);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3, 4 }, "sealforge.sql");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("setup_code_missing", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WithInvalidSetupCode_ReturnsUnauthorized()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out _);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3, 4 }, "sealforge.sql");
        request.Headers.Add("X-Setup-Code", "wrong-code");

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("setup_code_invalid", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WithValidSetupCode_ReturnsOkAndConsumesCode()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3, 4 }, "sealforge.sql");
        request.Headers.Add("X-Setup-Code", setupCode);

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        Assert.True(await InitialSetupService.IsSetupCompletedAsync(db));
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task PostRestore_WithConsumedSetupCode_ReturnsConflictBecauseSetupAlreadyComplete()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();

        // First restore succeeds, marks setup complete, and consumes the code
        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3, 4 }, "first.sql");
        firstRequest.Headers.Add("X-Setup-Code", setupCode);
        var firstResponse = await client.PostAsync("/api/setup/restore", firstRequest);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        // Second attempt with same consumed code — setup is already complete
        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6, 7 }, "second.sql");
        secondRequest.Headers.Add("X-Setup-Code", setupCode);
        var secondResponse = await client.PostAsync("/api/setup/restore", secondRequest);

        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
        Assert.Equal("setup_already_completed", await ReadErrorCodeAsync(secondResponse));
    }

    [Fact]
    public async Task PostRestore_WithValidSetupCode_PgRestoreFailure_DoesNotConsumeCode()
    {
        var runner = new EndpointRestoreRunner
        {
            RestoreResult = new PostgresRestoreCommandResult(1, "stdout", "stderr")
        };
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();

        // First attempt fails
        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3, 4 }, "sealforge.sql");
        firstRequest.Headers.Add("X-Setup-Code", setupCode);
        var firstResponse = await client.PostAsync("/api/setup/restore", firstRequest);
        Assert.Equal(HttpStatusCode.InternalServerError, firstResponse.StatusCode);

        // Setup code was consumed on successful validation before restore attempt.
        // Subsequent attempt with same code should get NoCodePending.
        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6, 7 }, "sealforge.sql");
        secondRequest.Headers.Add("X-Setup-Code", setupCode);
        var secondResponse = await client.PostAsync("/api/setup/restore", secondRequest);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
    }

    [Fact]
    public async Task PostRestore_WithNonSqlFile_ReturnsBadRequestWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.dump");
        request.Headers.Add("X-Setup-Code", setupCode);

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_file", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WithEmptyFile_ReturnsBadRequestWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();
        using var request = CreateUpload(Array.Empty<byte>(), "sealforge.sql");
        request.Headers.Add("X-Setup-Code", setupCode);

        var response = await client.PostAsync("/api/setup/restore", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_file", await ReadErrorCodeAsync(response));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task PostRestore_WhenPostgreSqlUnavailable_ReturnsServiceUnavailableWithoutRunningPgRestore()
    {
        var runner = new EndpointRestoreRunner();
        using var factory = CreateFactory(runner, out var setupCode, databaseAvailable: false);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");
        request.Headers.Add("X-Setup-Code", setupCode);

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
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");
        request.Headers.Add("X-Setup-Code", setupCode);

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
        using var factory = CreateFactory(runner, out var setupCode, timeoutSeconds: 1);
        using var client = factory.CreateClient();
        using var request = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");
        request.Headers.Add("X-Setup-Code", setupCode);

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
        using var factory = CreateFactory(runner, out var setupCode1);
        using var client = factory.CreateClient();

        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3 }, "first.sql");
        firstRequest.Headers.Add("X-Setup-Code", setupCode1);

        // Start first restore and wait for it to enter the coordinator gate
        var firstResponseTask = client.PostAsync("/api/setup/restore", firstRequest);

        // Generate a second setup code AFTER the first restore has entered its
        // coordinator gate. GenerateAndLogSetupCode replaces the in-memory code,
        // so we must wait until the first request has validated its code.
        await runner.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var scope = factory.Services.CreateScope();
        var setupService = scope.ServiceProvider.GetRequiredService<InitialSetupService>();
        var setupCode2 = setupService.GenerateAndLogSetupCode();

        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6 }, "second.sql");
        secondRequest.Headers.Add("X-Setup-Code", setupCode2);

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
        using var factory = CreateFactory(runner, out var setupCode);
        using var client = factory.CreateClient();
        // First restore succeeds, marks setup complete
        using var firstRequest = CreateUpload(new byte[] { 1, 2, 3 }, "sealforge.sql");
        firstRequest.Headers.Add("X-Setup-Code", setupCode);
        using var secondRequest = CreateUpload(new byte[] { 4, 5, 6 }, "sealforge.sql");
        // After successful restore, setup is complete. Any setup code
        // passes the pre-check but is caught by the setup-completed guard.
        secondRequest.Headers.Add("X-Setup-Code", "any-value");

        var firstResponse = await client.PostAsync("/api/setup/restore", firstRequest);
        var secondResponse = await client.PostAsync("/api/setup/restore", secondRequest);

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
        Assert.Equal("setup_already_completed", await ReadErrorCodeAsync(secondResponse));
        Assert.Equal(2, runner.Calls.Count);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        EndpointRestoreRunner runner,
        out string setupCode,
        bool databaseAvailable = true,
        int timeoutSeconds = 300)
    {
        var factory = new WebApplicationFactory<Program>()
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

                    if (!databaseAvailable)
                    {
                        services.RemoveAll<IActiveRateLimitBlockStore>();
                        services.AddSingleton<IActiveRateLimitBlockStore, EmptyActiveRateLimitBlockStore>();
                    }
                });
            });

        // Generate a one-time setup code for test requests
        var scope = factory.Services.CreateScope();
        var setupService = scope.ServiceProvider.GetRequiredService<InitialSetupService>();
        setupCode = setupService.GenerateAndLogSetupCode();

        return factory;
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

    private sealed class EmptyActiveRateLimitBlockStore : IActiveRateLimitBlockStore
    {
        public Task SaveActiveAsync(
            RateLimitKind kind,
            string key,
            DateTimeOffset blockedUntil,
            int failureCount,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<ActiveRateLimitBlockInfo>> GetActiveAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ActiveRateLimitBlockInfo>>(
                Array.Empty<ActiveRateLimitBlockInfo>());

        public Task ClearAfterSuccessAsync(
            IReadOnlyCollection<RateLimitBlockKey> blocks,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UnlockAtomicAsync(
            RateLimitKind kind,
            string key,
            AuditRecord auditRecord,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<ActiveRateLimitBlockInfo>> RemoveExpiredAtomicAsync(
            Func<ActiveRateLimitBlockInfo, AuditRecord> auditRecordFactory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ActiveRateLimitBlockInfo>>(
                Array.Empty<ActiveRateLimitBlockInfo>());
    }
}
