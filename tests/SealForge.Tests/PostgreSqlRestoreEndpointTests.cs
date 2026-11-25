using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;
using SealForge.Web.Auth;

namespace SealForge.Tests;

public sealed class PostgreSqlRestoreEndpointTests
{
    [Fact]
    public async Task AdminRestore_WithCustomDump_RunsPgRestoreAndReturnsOk()
    {
        var runner = new RecordingProcessRunner();
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);
        using var form = CreateRestoreForm("database.dump", "custom-dump-content"u8.ToArray());

        var response = await client.PostAsync("/admin/restore", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(runner.StartInfo);
        Assert.Equal("pg_restore", runner.StartInfo!.FileName);
        Assert.Contains("--clean", runner.StartInfo.ArgumentList);
        Assert.Contains("--exit-on-error", runner.StartInfo.ArgumentList);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    [Fact]
    public async Task AdminRestore_RejectsFilesWithoutDumpExtension()
    {
        var runner = new RecordingProcessRunner();
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);
        using var form = CreateRestoreForm("database.sql", "not-a-custom-dump"u8.ToArray());

        var response = await client.PostAsync("/admin/restore", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(runner.StartInfo);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    [Fact]
    public async Task AdminRestore_RejectsFilesLargerThanConfiguredLimit()
    {
        var runner = new RecordingProcessRunner();
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);
        using var form = CreateRestoreForm("database.dump", new byte[1024 * 1024 + 1]);

        var response = await client.PostAsync("/admin/restore", form);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Null(runner.StartInfo);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    [Fact]
    public async Task AdminRestore_WhenPgRestoreTimesOut_ReturnsGatewayTimeoutAndExitsMaintenanceMode()
    {
        var runner = new RecordingProcessRunner
        {
            Result = new ProcessExecutionResult(-1, "process timeout", TimedOut: true)
        };
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);
        using var form = CreateRestoreForm("database.dump", "custom-dump-content"u8.ToArray());

        var response = await client.PostAsync("/admin/restore", form);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    [Fact]
    public async Task AdminRestore_KeepsMaintenanceModeEnabledUntilPgRestoreCompletes()
    {
        var runner = new BlockingProcessRunner();
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);
        using var form = CreateRestoreForm("database.dump", "custom-dump-content"u8.ToArray());

        var restoreTask = client.PostAsync("/admin/restore", form);
        var started = await Task.WhenAny(runner.Started.Task, Task.Delay(TimeSpan.FromSeconds(1)));

        try
        {
            Assert.Same(runner.Started.Task, started);
            Assert.True(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);

            var blockedResponse = await client.GetAsync("/maintenance-check");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, blockedResponse.StatusCode);
        }
        finally
        {
            runner.Complete();
        }

        var response = await restoreTask;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    private static WebApplicationFactory<Program> CreateFactory(IExternalProcessRunner processRunner)
    {
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IDataProtectionProvider>();
                    services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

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
                    var dbOptions = new DbContextOptionsBuilder<SealForgeDbContext>()
                        .UseInMemoryDatabase($"restore-endpoint-{Guid.NewGuid():N}")
                        .Options;
                    services.AddScoped(_ => new SealForgeDbContext(dbOptions));

                    services.RemoveAll<IExternalProcessRunner>();
                    services.AddSingleton(processRunner);

                    services.RemoveAll<PostgreSqlBackupRestoreOptions>();
                    services.AddSingleton(new PostgreSqlBackupRestoreOptions
                    {
                        ConnectionString = "Host=localhost;Port=5432;Database=sealforge;Username=postgres",
                        PgRestorePath = "pg_restore",
                        CommandTimeoutSeconds = 30,
                        TemporaryDirectory = Path.Combine(Path.GetTempPath(), $"sealforge-restore-test-{Guid.NewGuid():N}"),
                        MaxRestoreBytes = 1024 * 1024
                    });

                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, NoOpAuditService>();

                    services.AddAuthentication(RestoreEndpointTestAuthenticationHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, RestoreEndpointTestAuthenticationHandler>(
                            RestoreEndpointTestAuthenticationHandler.SchemeName,
                            _ => { });
                    services.PostConfigure<AuthorizationOptions>(options =>
                    {
                        options.AddPolicy(AuthConstants.InteractiveAdminPolicy, policy =>
                        {
                            policy.AuthenticationSchemes.Clear();
                            policy.AuthenticationSchemes.Add(RestoreEndpointTestAuthenticationHandler.SchemeName);
                            policy.RequireAuthenticatedUser();
                            policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive);
                            policy.RequireClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue);
                            policy.RequireClaim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue);
                            policy.RequireRole("InteractiveUser");
                        });
                    });
                });
            });

        // Seed setup-complete data so SetupRedirectMiddleware passes through.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.AuthRealms.Add(new AuthRealm("Local Realm", AuthRealmProviderType.Local));
            db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "TRUE"));
            db.SaveChanges();
        }

        return factory;
    }

    private static HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        return client;
    }

    private static MultipartFormDataContent CreateRestoreForm(string fileName, byte[] content)
    {
        var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var form = new MultipartFormDataContent();
        form.Add(fileContent, "restoreFile", fileName);
        return form;
    }

    private sealed class RecordingProcessRunner : IExternalProcessRunner
    {
        public ProcessStartInfo? StartInfo { get; private set; }
        public ProcessExecutionResult Result { get; set; } = new(0, string.Empty, TimedOut: false);

        public Task<ProcessExecutionResult> RunAsync(
            ProcessStartInfo startInfo,
            Stream? standardOutputDestination,
            CancellationToken cancellationToken = default)
        {
            StartInfo = startInfo;
            return Task.FromResult(Result);
        }
    }

    private sealed class BlockingProcessRunner : IExternalProcessRunner
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ProcessExecutionResult> RunAsync(
            ProcessStartInfo startInfo,
            Stream? standardOutputDestination,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return new ProcessExecutionResult(0, string.Empty, TimedOut: false);
        }

        public void Complete() => _release.TrySetResult();
    }

    private sealed class NoOpAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RestoreEndpointTestAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "RestoreEndpointTest";

        public RestoreEndpointTestAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(CreatePrincipal(), SchemeName)));
        }

        public static ClaimsPrincipal CreatePrincipal()
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AdminUserIdClaim, "00000000-0000-0000-0000-000000000001"),
                new Claim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive),
                new Claim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue),
                new Claim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue),
                new Claim(ClaimTypes.Role, "InteractiveUser")
            };
            return new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        }
    }
}
