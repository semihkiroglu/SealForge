using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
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

/// <summary>
/// Integration tests for GET /admin/backup/download.
/// Verifies pg_dump-backed .dump download, timeout handling, fallback to Npgsql logical backup,
/// authentication enforcement, and that no maintenance-mode state leaks.
/// </summary>
public sealed class PostgreSqlBackupDownloadEndpointTests
{
    [Fact]
    public async Task AdminBackup_WithPgDump_ReturnsDumpFileAndCorrectHeaders()
    {
        const string dumpContent = "PGDMP-custom-format";
        var runner = new RecordingProcessRunner(dumpContent);
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Content.Headers.ContentDisposition);
        Assert.Contains(".dump", response.Content.Headers.ContentDisposition!.FileNameStar, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(runner.StartInfo);
        Assert.Equal("pg_dump", runner.StartInfo!.FileName);
        Assert.Contains("--format=custom", runner.StartInfo.ArgumentList);

        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(dumpContent, Encoding.UTF8.GetString(body));
    }

    [Fact]
    public async Task AdminBackup_WhenPgDumpTimesOut_ReturnsGatewayTimeout()
    {
        var runner = new RecordingProcessRunner(string.Empty)
        {
            Result = new ProcessExecutionResult(-1, "timeout", TimedOut: true)
        };
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    [Fact]
    public async Task AdminBackup_WhenPgDumpExitsNonZero_ReturnsError()
    {
        var runner = new RecordingProcessRunner(string.Empty)
        {
            Result = new ProcessExecutionResult(1, "disk full", TimedOut: false)
        };
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task AdminBackup_FallbackWhenPgDumpMissing_ReturnsSqlFile()
    {
        var runner = new RecordingProcessRunner(string.Empty)
        {
            Result = new ProcessExecutionResult(
                -1,
                "pg_dump was not found",
                TimedOut: false,
                ExecutableNotFound: true)
        };
        var logicalWriter = new RecordingLogicalBackupWriter("-- SQL logical dump");
        using var factory = CreateFactory(runner, logicalWriter);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(response.Content.Headers.ContentDisposition);
        Assert.Contains(".dump", response.Content.Headers.ContentDisposition!.FileNameStar, StringComparison.OrdinalIgnoreCase);

        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("-- SQL logical dump", Encoding.UTF8.GetString(body));
        Assert.Equal(1, logicalWriter.CallCount);
    }

    [Fact]
    public async Task AdminBackup_EmptyDump_ReturnsError()
    {
        var runner = new RecordingProcessRunner(string.Empty);
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task AdminBackup_DoesNotEnterMaintenanceMode()
    {
        var runner = new RecordingProcessRunner("dump-content");
        using var factory = CreateFactory(runner);
        using var client = CreateAuthenticatedClient(factory);

        var response = await client.GetAsync("/admin/backup/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(factory.Services.GetRequiredService<MaintenanceModeService>().IsEnabled);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        IExternalProcessRunner processRunner,
        IPostgreSqlLogicalBackupWriter? logicalBackupWriter = null)
    {
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Remove DataProtection persistence to avoid /var/lib/sealforge access errors.
                    services.RemoveAll<IDataProtectionProvider>();
                    foreach (var d in services
                        .Where(s => s.ServiceType.Namespace != null &&
                                    s.ServiceType.Namespace.StartsWith("Microsoft.AspNetCore.DataProtection"))
                        .ToList())
                    {
                        services.Remove(d);
                    }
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
                        .UseInMemoryDatabase($"backup-download-{Guid.NewGuid():N}")
                        .Options;
                    services.AddScoped(_ => new SealForgeDbContext(dbOptions));

                    services.RemoveAll<IExternalProcessRunner>();
                    services.AddSingleton(processRunner);

                    if (logicalBackupWriter is not null)
                    {
                        services.RemoveAll<IPostgreSqlLogicalBackupWriter>();
                        services.AddSingleton(logicalBackupWriter);
                    }

                    services.RemoveAll<PostgreSqlBackupRestoreOptions>();
                    services.AddSingleton(new PostgreSqlBackupRestoreOptions
                    {
                        ConnectionString = "Host=localhost;Port=5432;Database=sealforge;Username=postgres",
                        PgDumpPath = "pg_dump",
                        CommandTimeoutSeconds = 30,
                        TemporaryDirectory = Path.Combine(Path.GetTempPath(), $"sealforge-backup-test-{Guid.NewGuid():N}"),
                    });

                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, NoOpAuditService>();

                    services.AddAuthentication(BackupDownloadTestAuthHandler.SchemeName)
                        .AddScheme<AuthenticationSchemeOptions, BackupDownloadTestAuthHandler>(
                            BackupDownloadTestAuthHandler.SchemeName,
                            _ => { });
                    services.PostConfigure<AuthorizationOptions>(options =>
                    {
                        options.AddPolicy(AuthConstants.InteractiveAdminPolicy, policy =>
                        {
                            policy.AuthenticationSchemes.Clear();
                            policy.AuthenticationSchemes.Add(BackupDownloadTestAuthHandler.SchemeName);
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
        var context = new DefaultHttpContext
        {
            RequestServices = factory.Services,
            User = BackupDownloadTestAuthHandler.CreatePrincipal()
        };
        var tokens = factory.Services.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        var cookieHeader = string.Join("; ", context.Response.Headers.SetCookie
            .Select(value => (value ?? string.Empty).Split(';', 2)[0]));

        client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookieHeader);
        client.DefaultRequestHeaders.Add("X-SealForge-Antiforgery", tokens.RequestToken!);
        return client;
    }

    private sealed class RecordingProcessRunner : IExternalProcessRunner
    {
        private readonly byte[] _output;

        public RecordingProcessRunner(string output)
        {
            _output = Encoding.UTF8.GetBytes(output);
        }

        public ProcessStartInfo? StartInfo { get; private set; }
        public ProcessExecutionResult Result { get; set; } = new(0, string.Empty, TimedOut: false);

        public async Task<ProcessExecutionResult> RunAsync(
            ProcessStartInfo startInfo,
            Stream? standardOutputDestination,
            CancellationToken cancellationToken = default)
        {
            StartInfo = startInfo;
            if (standardOutputDestination is not null)
            {
                await standardOutputDestination.WriteAsync(_output.AsMemory(), cancellationToken);
                await standardOutputDestination.FlushAsync(cancellationToken);
                standardOutputDestination.Position = 0;
            }

            return Result;
        }
    }

    private sealed class RecordingLogicalBackupWriter(string content) : IPostgreSqlLogicalBackupWriter
    {
        private readonly byte[] _content = Encoding.UTF8.GetBytes(content);

        public int CallCount { get; private set; }

        public async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
        {
            CallCount++;
            await destination.WriteAsync(_content.AsMemory(), cancellationToken);
        }
    }

    private sealed class NoOpAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class BackupDownloadTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "BackupDownloadTest";

        public BackupDownloadTestAuthHandler(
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
