using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using MudBlazor.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Application.Policies;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Infrastructure.Logging;
using SealForge.Infrastructure.Ldap;
using SealForge.Infrastructure.Services;
using SealForge.Infrastructure.Storage;
using SealForge.Web.Auth;
using SealForge.Web.Components;
using SealForge.Web.HealthChecks;
using SealForge.Web.Infrastructure;
using SealForge.Web.Middleware;
using SealForge.Web.Security;
using SealForge.Web.Services;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Provisioned secrets (INTERNAL_API_SECRET, SecretProtector key) are written
// by the one-shot sealforge-secret-init service into the shared app-secrets
// volume. AddKeyPerFile maps file names to config keys
// (Worker__InternalApiSecret -> Worker:InternalApiSecret); env vars still win
// when both are present, which keeps local dev overrides working.
builder.Configuration.AddKeyPerFile(
    directoryPath: "/run/sealforge-secrets",
    optional: true,
    reloadOnChange: false);

var artifactStoragePath = builder.Configuration["HealthChecks:ArtifactStoragePath"]
    ?? "/var/lib/sealforge/artifacts";
var dataProtectionKeysPath = builder.Configuration["HealthChecks:DataProtectionKeysPath"]
    ?? "/var/lib/sealforge/dataprotection-keys";

// Emit one structured JSON object per log entry for container/SIEM ingestion.
builder.Logging.AddSealForgeJsonConsole();

// ── Upload Size Configuration ────────────────────────────────
// Parse SEALFORGE_MAX_UPLOAD_SIZE; fail startup if invalid or over-cap.
var maxUploadSizeValue = builder.Configuration.GetValue<string>("SEALFORGE_MAX_UPLOAD_SIZE") ?? "1024m";
var maxUploadSizeBytes = UploadSizeParser.ParseToBytes(maxUploadSizeValue);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = maxUploadSizeBytes;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = maxUploadSizeBytes;
});


// Add services to the container.
var sealForgeConnectionString = builder.Configuration.GetConnectionString("SealForgeDb") ??
    "Host=localhost;Database=sealforge;Username=postgres;Password=postgres";

// AddSealForgeDbContext registers SealForgeDbContext as Scoped (Blazor-compatible).
// Simplest approach — avoids EF Core 10's IDbContextFactory singleton→scoped DI conflict.
builder.Services.AddDbContext<SealForgeDbContext>((serviceProvider, options) =>
    options.UseNpgsql(sealForgeConnectionString)
        .UseApplicationServiceProvider(serviceProvider));
builder.Services.AddSingleton<IRuntimeConfigurationService, RuntimeConfigurationService>();

// PostgreSQL backup/restore runs in the Web container through the native
// postgresql-client tools. The password is passed to the child process via
// PGPASSWORD by PostgreSqlBackupRestoreService, never as an argument.
builder.Services.AddSingleton(new PostgreSqlBackupRestoreOptions
{
    ConnectionString = sealForgeConnectionString,
    PgDumpPath = builder.Configuration["PostgreSqlBackupRestore:PgDumpPath"] ?? "pg_dump",
    PgRestorePath = builder.Configuration["PostgreSqlBackupRestore:PgRestorePath"] ?? "pg_restore",
    CommandTimeoutSeconds = builder.Configuration.GetValue(
        "PostgreSqlBackupRestore:CommandTimeoutSeconds", 1800),
    TemporaryDirectory = builder.Configuration["PostgreSqlBackupRestore:TemporaryDirectory"]
        ?? Path.Combine(Path.GetTempPath(), "sealforge-backups"),
    MaxRestoreBytes = builder.Configuration.GetValue(
        "PostgreSqlBackupRestore:MaxRestoreBytes", 4L * 1024 * 1024 * 1024)
});
builder.Services.AddSingleton<IExternalProcessRunner, ExternalProcessRunner>();
builder.Services.AddScoped<IPostgreSqlLogicalBackupWriter, NpgsqlLogicalBackupWriter>();
builder.Services.AddScoped<PostgreSqlBackupRestoreService>();
builder.Services.AddSingleton<MaintenanceModeService>();

// ── Initial Setup Restore Services ──────────────────────────────
builder.Services.AddSingleton<InitialSetupRestoreCoordinator>();
builder.Services.AddSingleton<IPostgresRestoreCommandRunner, PostgresRestoreCommandRunner>();
builder.Services.AddSingleton<IDatabaseConnectionProbe, EfCoreDatabaseConnectionProbe>();
builder.Services.AddScoped<InitialSetupRestoreService>();

builder.Services.Configure<DiskSpaceHealthCheckOptions>(options =>
{
    options.ArtifactStoragePath = artifactStoragePath;
    options.PgDataPath = builder.Configuration["HealthChecks:PgDataPath"];
    options.DegradedUsageThreshold = builder.Configuration.GetValue(
        "HealthChecks:DiskDegradedUsageThreshold", 0.90d);
});
builder.Services.AddSingleton<IDiskSpaceProbe, DriveInfoDiskSpaceProbe>();
builder.Services.AddHealthChecks()
    .AddCheck<NpgsqlHealthCheck>("postgres", failureStatus: HealthStatus.Unhealthy)
    .AddCheck<WorkerLivenessHealthCheck>("worker", failureStatus: HealthStatus.Degraded)
    .AddCheck<DiskSpaceHealthCheck>("disk-space", failureStatus: HealthStatus.Degraded)
    .AddCheck<TlsCertificateHealthCheck>("tls_certificate", failureStatus: HealthStatus.Degraded)
    .AddCheck<WorkerTokenHealthCheck>("token-health", failureStatus: HealthStatus.Degraded)
    .AddCheck<TrustBundleHealthCheck>("trust-bundle", failureStatus: HealthStatus.Degraded)
    .AddCheck<RateLimitPersistenceHealthCheck>("rate-limit-persistence", failureStatus: HealthStatus.Unhealthy);

builder.Services.AddScoped<IAuditService, DefaultAuditService>();
// Audit rows inherit the request's client IP when a writer omits SourceIp.
// Singleton: IHttpContextAccessor is itself singleton and reads the ambient
// request, so this is safe from either a scoped or the root provider.
builder.Services.AddSingleton<IClientIpAccessor, HttpContextClientIpAccessor>();
builder.Services.AddScoped<ILoginRateLimitAuditPublisher, LoginRateLimitAuditPublisher>();
builder.Services.AddScoped<DownloadGate>();
builder.Services.AddScoped<ISigningPermissionAuthorizationService, SigningPermissionAuthorizationService>();
builder.Services.AddScoped<SigningJobQueueService>();
builder.Services.AddScoped<IHealthWarningService, HealthWarningService>();
builder.Services.AddScoped<IHealthWarningDataProvider, HealthWarningDataProvider>();
builder.Services.AddScoped<ITokenHealthProvider, TokenHealthProvider>();
builder.Services.AddScoped<INotificationService, NotificationService>();


// Singleton: TLS certificate metadata caching from trusted proxy headers
builder.Services.AddSingleton<ITlsCertificateMetadataService, TlsCertificateMetadataService>();

// Retention: periodic cleanup of expired artifacts
builder.Services.AddSingleton<IArtifactRetentionService, ArtifactRetentionService>();
builder.Services.AddHostedService(sp => (ArtifactRetentionService)sp.GetRequiredService<IArtifactRetentionService>());

// Page-scoped polling uses real timers in production and manual timers in bUnit.
builder.Services.AddSingleton<IPagePollingTimerFactory, PeriodicPagePollingTimerFactory>();

// Health snapshot: periodic background collection + cache for /health and Health page
builder.Services.AddSingleton<HealthSnapshotService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HealthSnapshotService>());

// ── Security Services ────────────────────────────────────────────
builder.Services.AddScoped<IApiKeyHasher, ApiKeyHasher>();
builder.Services.AddScoped<IApiKeyCredentialService, ApiKeyCredentialService>();
builder.Services.AddScoped<IApiClientAccessPolicy, ApiClientAccessPolicy>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<MfaReVerificationTicketStore>();
builder.Services.AddSingleton<ISessionActivityStore, SessionActivityStore>();
builder.Services.AddSingleton<IApiClientRateLimiter>(_ =>
    new InMemoryApiClientRateLimiter(maxRequests: 100, windowSeconds: 60));
// Active blocks survive restarts through IActiveRateLimitBlockStore; the
// counters behind those blocks stay process-local.
builder.Services.AddSingleton<IActiveRateLimitBlockStore, EfActiveRateLimitBlockStore>();
builder.Services.AddSingleton<InMemoryInteractiveLoginRateLimiter>(_ =>
    new InMemoryInteractiveLoginRateLimiter(
        maxFailures: 5,
        failureWindowSeconds: 300,
        blockDurationSeconds: 900));
builder.Services.AddSingleton<IInteractiveLoginRateLimiter>(sp =>
    sp.GetRequiredService<InMemoryInteractiveLoginRateLimiter>());
builder.Services.AddSingleton<IAdminMfaStepUpRateLimiter>(_ =>
    new InMemoryAdminMfaStepUpRateLimiter(
        maxFailures: 3,
        failureWindowSeconds: 300,
        blockDurationSeconds: 900));
builder.Services.AddSingleton<InMemoryPasswordResetRateLimiter>(_ =>
    new InMemoryPasswordResetRateLimiter(
        consumeMaxFailures: 10,
        generateMaxRequests: 20,
        windowSeconds: 900,
        blockDurationSeconds: 900));
builder.Services.AddSingleton<IPasswordResetRateLimiter>(sp =>
    sp.GetRequiredService<InMemoryPasswordResetRateLimiter>());
builder.Services.AddSingleton<RateLimitPersistenceHealthState>();
builder.Services.AddSingleton<RateLimitBlockPersistenceService>();
builder.Services.AddSingleton<IRateLimitBlockPersistence>(sp =>
    sp.GetRequiredService<RateLimitBlockPersistenceService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<RateLimitBlockPersistenceService>());
builder.Services.AddScoped<IInteractiveMfaPolicy, InteractiveMfaPolicy>();
builder.Services.AddScoped<ILdapLoginPolicy, LdapLoginPolicy>();
// LDAP runs through System.DirectoryServices.Protocols. Login depends only on
// ILdapAuthenticator; admin directory lookups use ILdapDirectoryService.
builder.Services.AddScoped<ILdapAuthenticator, LdapAuthenticator>();
builder.Services.AddScoped<ILdapDirectoryService, LdapDirectoryService>();
builder.Services.AddScoped<ITotpVerificationService, TotpVerificationService>();
builder.Services.AddScoped<InteractiveLoginService>();
builder.Services.AddScoped<AdminPasswordResetService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<InteractiveMfaFreshnessService>();
builder.Services.AddScoped<MfaReVerificationService>();
builder.Services.AddSingleton<LoginResultCache>();

builder.Services.AddScoped<SecurityStampValidator>();
builder.Services.AddScoped<SessionManagementService>();
builder.Services.AddSingleton<InitialSetupService>();

// Register secret protector for encrypted storage (TOTP secrets, LDAP bind secrets, etc.)
var secretProtectorKeyPath = builder.Configuration.GetValue<string>("SecretProtector:KeyFilePath")
    ?? "/run/secrets/sealforge_protector_key";
var fallbackEnvironmentAllowed = builder.Environment.IsDevelopment()
    || builder.Environment.IsEnvironment("Testing")
    || builder.Environment.IsEnvironment("IntegrationTest");
var secretProtectorAllowDevelopmentFallback = fallbackEnvironmentAllowed
    && builder.Configuration.GetValue("SecretProtector:AllowDevelopmentFallback", true);
var configuredFailOnMissingKey = builder.Configuration.GetValue<bool?>("SecretProtector:FailOnMissingKey");
var secretProtectorFailOnMissingKey = configuredFailOnMissingKey ?? !secretProtectorAllowDevelopmentFallback;

// Construct eagerly so invalid production key material fails before the host can
// read or write protected secrets. The fallback is never allowed in production.
var secretProtector = new FileBasedSecretProtector(
    secretProtectorKeyPath,
    failOnMissingKey: secretProtectorFailOnMissingKey,
    allowDevelopmentFallback: secretProtectorAllowDevelopmentFallback);
builder.Services.AddSingleton<ISecretProtector>(secretProtector);

// Register the admin action auth service BEFORE auth middleware so it's available
builder.Services.AddScoped<IAdminActionAuthorizationService, DefaultAdminActionAuthorizationService>();

// ── Session C-layer: circuit-aware session validation ────────────
// Revalidating provider — checks session store + security stamp every 30 s
// and flips stale circuits to anonymous.
builder.Services.AddScoped<SealForgeRevalidatingAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp =>
    sp.GetRequiredService<SealForgeRevalidatingAuthenticationStateProvider>());

// Per-action guard — closes the ≤30 s revalidation window for mutating ops.
builder.Services.AddScoped<ISessionAuthorizationGuard, SessionAuthorizationGuard>();

// Circuit handler — defense-in-depth reconnect validation + observability.
builder.Services.AddScoped<CircuitHandler, SessionCircuitHandler>();

// Admin management services for user enable/disable/role and signing assignment CRUD
builder.Services.AddScoped<IUserManagementService, AdminUserManagementService>();
builder.Services.AddScoped<AdminAuthRealmService>();
builder.Services.AddScoped<ISigningAssignmentManagementService, AdminSigningAssignmentManagementService>();
builder.Services.AddScoped<AdminApiClientService>();
builder.Services.AddScoped<RateLimitAdminService>();
builder.Services.AddScoped<ITokenConfigurationService, AdminTokenConfigurationService>();

// ── Worker internal API auth handler ───────────────────────────
// Every Web→worker HTTP call must carry the shared secret. The handler
// is transient so the HttpClientFactory creates a fresh instance per
// request, and the secret is read once at resolution time.
builder.Services.AddTransient<WorkerInternalAuthHandler>();

var workerStatusApiUrl = builder.Configuration["Worker:StatusApiUrl"]
    ?? "http://sealforge-worker-jsign:8081/";
var workerStatusApiTimeoutSeconds = builder.Configuration.GetValue(
    "Worker:StatusApiTimeoutSeconds", 15);
builder.Services.AddHttpClient<WorkerTokenStatusService>(client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
})
    .AddHttpMessageHandler<WorkerInternalAuthHandler>();

builder.Services.AddHttpClient<TrustBundleStatusService>(client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
})
    .AddHttpMessageHandler<WorkerInternalAuthHandler>();

builder.Services.AddHttpClient<ICertificateKeyVerifier, WorkerCertificateKeyVerifier>(client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
}).AddHttpMessageHandler<WorkerInternalAuthHandler>();

builder.Services.AddHttpClient<WorkerTokenSlotsService>(client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
})
    .AddHttpMessageHandler<WorkerInternalAuthHandler>();

builder.Services.AddHttpClient<WorkerPinSecretService>(client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
})
    .AddHttpMessageHandler<WorkerInternalAuthHandler>();

builder.Services.AddHttpClient("WorkerTokenHealth", client =>
{
    client.BaseAddress = new Uri(workerStatusApiUrl, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(workerStatusApiTimeoutSeconds, 1, 30));
})
    .AddHttpMessageHandler<WorkerInternalAuthHandler>();

// ── Authentication ───────────────────────────────────────────────
builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.Cookie.Name = ".SealForge.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromMinutes(RuntimeConfigurationDefaults.SessionAbsoluteLifetimeMaximumMinutes);
        options.SlidingExpiration = false;
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/access-denied";

        // Enforce idle timeout and absolute lifetime via cookie claims
        // and server-authoritative activity store, then validate user
        // security stamp for session revocation.
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var now = DateTimeOffset.UtcNow;
                var principal = context.Principal;

                var sessionManagement = context.HttpContext.RequestServices
                    .GetRequiredService<SessionManagementService>();
                var sessionResult = await sessionManagement.ValidateAsync(
                    principal,
                    now,
                    context.HttpContext.RequestAborted);
                if (!sessionResult.IsValid)
                {
                    context.RejectPrincipal();
                    return;
                }

                if (principal is null)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Validate user security stamp against DB — reject if user missing,
                // disabled, or stamp has been rotated (session revoked).
                // Fail-closed: when the DB is unreachable the stamp cannot be
                // verified — reject the principal instead of letting the
                // request surface a 500 (the DB-down middleware redirects
                // interactive requests to /database-unavailable shortly after).
                var validator = context.HttpContext.RequestServices
                    .GetRequiredService<SecurityStampValidator>();
                try
                {
                    var stampResult = await validator.ValidateAsync(principal);
                    if (!stampResult.IsValid)
                    {
                        // Proactively revoke in the store so sibling circuits
                        // see the revocation immediately.
                        var store = context.HttpContext.RequestServices
                            .GetRequiredService<ISessionActivityStore>();
                        var sid = principal.FindFirst(AuthConstants.SessionIdClaim)?.Value;
                        if (!string.IsNullOrWhiteSpace(sid))
                        {
                            store.Revoke(sid, "security-stamp-invalid");
                        }
                        context.RejectPrincipal();
                        return;
                    }
                }
                catch (Exception ex) when (ex is NpgsqlException or System.Data.Common.DbException
                    || ex.InnerException is NpgsqlException or System.Data.Common.DbException)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Update last activity timestamp and renew the cookie
                // (claims mutation requires re-issuing the ticket)
                if (SessionManagementService.RefreshLastActivityClaim(principal, now))
                {
                    context.ShouldRenew = true;
                }
            }
        };
    })
    .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
        AuthConstants.ApiKeyScheme, null);

// ── Authorization Policies ──────────────────────────────────────
builder.Services.AddAuthorization(options =>
{
    // API client policy: requires API key authentication
    options.AddPolicy(AuthConstants.ApiClientPolicy, policy =>
    {
        policy.AuthenticationSchemes.Add(AuthConstants.ApiKeyScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodApiKey);
        policy.RequireAssertion(context =>
        {
            var requiredScope = (context.Resource as HttpContext)?
                .GetEndpoint()?
                .Metadata
                .GetMetadata<ApiScopeMetadata>()?
                .Scope;

            return !string.IsNullOrWhiteSpace(requiredScope) &&
                context.User.HasClaim(claim =>
                    claim.Type == ClaimTypes.Role &&
                    string.Equals(claim.Value, requiredScope, StringComparison.OrdinalIgnoreCase));
        });
    });

    // Interactive user policy: requires interactive cookie with MFA (admin not required)
    options.AddPolicy(AuthConstants.InteractiveUserPolicy, policy =>
    {
        policy.AuthenticationSchemes.Add(CookieAuthenticationDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive);
        policy.RequireClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue);
    });

    // Interactive admin policy: requires interactive cookie with MFA and admin role
    options.AddPolicy(AuthConstants.InteractiveAdminPolicy, policy =>
    {
        policy.AuthenticationSchemes.Add(CookieAuthenticationDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive);
        policy.RequireClaim(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue);
        policy.RequireClaim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue);
        policy.RequireRole("InteractiveUser");
    });
});

// Razor components and Blazor Server
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// MudBlazor — Material Design component library
builder.Services.AddMudServices();

builder.Services.AddCascadingAuthenticationState();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddScoped<IArtifactTypeDetector, ArtifactTypeDetector>();
builder.Services.AddScoped<IArtifactStorage>(sp =>
    new LocalArtifactStorage(artifactStoragePath));

// HttpContext accessor for login pages
builder.Services.AddHttpContextAccessor();

// DataProtection key persistence (avoid ephemeral key warning on every restart)
builder.Services.AddDataProtection()
    .SetApplicationName("SealForge")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));

var app = builder.Build();

// Establish the correlation scope before any request-processing middleware.
app.UseMiddleware<CorrelationIdMiddleware>();

// ── TLS Metadata Middleware ───────────────────────────────────
// Reads X-SealForge-Tls-* headers from trusted reverse proxy
// requests and caches certificate metadata for health display
// and fingerprint change detection.
// MUST RUN BEFORE forwarded headers middleware so that
// HttpContext.Connection.RemoteIpAddress still holds the direct
// Nginx peer IP, not the external client IP
// that UseForwardedHeaders will inject from X-Forwarded-For.
// Trusted-header validation (IsTrustedRemoteIp) relies on the
// real peer address, not the forwarded client IP.
app.UseMiddleware<TlsMetadataMiddleware>();

// ── Forwarded Headers (HTTPS termination behind Nginx) ──────────
// Trust forwarded headers only from explicitly configured proxy
// addresses/networks. Broad RFC1918 trust would let a direct Web
// exposure accept attacker-controlled forwarding headers.
// The configured flags include ForwardedHeaders.XForwardedFor,
// ForwardedHeaders.XForwardedProto, and ForwardedHeaders.XForwardedHost.
// Must run after TlsMetadataMiddleware (which needs the raw peer IP)
// and before UseHttpsRedirection.
// See: https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer
var forwardedHeadersOptions = TrustedProxyConfiguration.Create(builder.Configuration);

// Log the active proxy trust configuration for operational visibility.
// A warning is emitted if no external proxies are configured — the app
// would silently ignore all forwarded headers from non-loopback peers,
// meaning direct access (without Nginx) safely uses the raw peer IP
// but loses the real client IP behind a proxy.
TrustedProxyConfiguration.LogConfiguration(app.Logger, forwardedHeadersOptions);

app.UseForwardedHeaders(forwardedHeadersOptions);

// ── Auto-migrate database on startup ────────────────────────────
// Skip DB operations in IntegrationTest environment (WebApplicationFactory tests).
if (!app.Environment.IsEnvironment("IntegrationTest"))
{
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        try
        {
            db.Database.Migrate();
            await AuthRealmBootstrapper.EnsureLocalRealmAsync(db);
            // SEC-REVIEW P1-2: least-privilege worker DB role (idempotent).
            // The worker connects with this role instead of the superuser.
            var workerDbPassword = builder.Configuration["WorkerDbPassword"]
                ?? "sealforge_worker_pw";
            await DbRoleBootstrapper.EnsureWorkerRoleAsync(db, workerDbPassword);
            app.Logger.LogInformation("Database migrations applied, local authentication realm verified, worker role ensured");
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Database migration failed — app may start with incomplete schema");
        }
    }

    // ── Initial rate-limit block hydration ───────────────────────────
    // Must finish before the host serves requests: a principal that was
    // blocked before the restart must not get a clean limiter. A failed
    // read aborts startup instead of continuing with empty limiters.
    {
        var persistence = app.Services.GetRequiredService<IRateLimitBlockPersistence>();
        await RateLimitStartupHydration.RunAsync(persistence, app.Logger, CancellationToken.None);
    }

    // ── Initial Setup Check ───────────────────────────────────────────
    // If setup is required (SetupCompleted != true AND no admin exists),
    // generate a setup code and print it to the logs.
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var setupService = scope.ServiceProvider.GetRequiredService<InitialSetupService>();
        try
        {
            if (await InitialSetupService.IsSetupRequiredAsync(db))
            {
                setupService.GenerateAndLogSetupCode();
                app.Logger.LogWarning("Initial Setup is required — setup code has been generated and printed above.");
            }
            else
            {
                app.Logger.LogInformation("Initial Setup is not required — skipping setup code generation.");
            }
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Failed to check initial setup status — setup code may not be available.");
        }
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
// DB-down gate runs BEFORE authentication: the cookie security-stamp
// validator hits the DB without a try/catch (SecurityStampValidator.cs),
// so a down DB would throw 500 inside OnValidatePrincipal before any
// post-auth middleware could redirect. Snapshot-based check is DB-free.
app.UseMiddleware<DatabaseUnavailableMiddleware>();
// Serve real static/component assets before the setup gate so fingerprinted
// paths don't need brittle entries in SetupRedirectMiddleware.AllowList.
app.UseStaticFiles();
app.MapStaticAssets().ShortCircuit();
app.UseMiddleware<SetupRedirectMiddleware>();

// ── Public initial-setup restore endpoint (no auth/antiforgery required) ─
app.MapInitialSetupRestoreEndpoint();

app.UseAntiforgery();

// ── Authentication & Authorization Middleware ────────────────────
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<MaintenanceModeMiddleware>();
app.UseMiddleware<DatabaseUnavailableMiddleware>();

// ── Public health endpoint (dual-mode) ──────────────────────────
// Unauthenticated: minimal {"status":"Healthy"} for Docker/orchestrator
// probes. With a Bearer API key bearing the health:read scope the
// endpoint returns a full component breakdown (status, duration,
// components[]).  Never returns 401/403 — unauthenticated callers
// always receive the minimal response.
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";

        // Read from the background snapshot cache. If the service has not yet
        // produced its first snapshot (the first tick runs immediately, so
        // this is only possible during the first milliseconds of startup),
        // fall back to the live check the middleware just ran.
        var snapshotService = context.RequestServices.GetRequiredService<HealthSnapshotService>();
        var snapshot = snapshotService.GetCurrent();
        var effectiveReport = snapshot?.Report ?? report;
        var checkedAt = snapshot?.CheckedAtUtc ?? DateTimeOffset.UtcNow;

        // Try optional API key authentication for detailed response
        var authHeader = context.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var authService = context.RequestServices.GetRequiredService<IAuthenticationService>();
            var authResult = await authService.AuthenticateAsync(context, AuthConstants.ApiKeyScheme);

            if (authResult.Succeeded &&
                authResult.Principal.HasClaim(ClaimTypes.Role, ApiScope.HealthRead.GetName()))
            {
                // Detailed component breakdown (same shape as former /admin/api/health)
                var components = effectiveReport.Entries
                    .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => new
                    {
                        name = entry.Key,
                        status = entry.Value.Status.ToString(),
                        duration = Math.Round(entry.Value.Duration.TotalMilliseconds, 3),
                        description = entry.Value.Description,
                        data = entry.Value.Data.ToDictionary(item => item.Key, item => item.Value)
                    })
                    .ToArray();

                await context.Response.WriteAsJsonAsync(new
                {
                    status = effectiveReport.Status.ToString(),
                    duration = Math.Round(effectiveReport.TotalDuration.TotalMilliseconds, 3),
                    components,
                    checkedAt = checkedAt.ToString("O")
                });
                return;
            }

            // Rate-limited API key → 429 (handler already consumed the token;
            // the response writer surfaces the handler's rate-limit decision)
            if (authResult.Failure?.Message == "Rate limit exceeded")
            {
                context.Response.StatusCode = 429;
                await context.Response.WriteAsJsonAsync(new { error = "Rate limit exceeded" });
                return;
            }
        }

        // Minimal response — never 401/403
        await context.Response.WriteAsJsonAsync(new
        {
            status = effectiveReport.Status.ToString(),
            checkedAt = checkedAt.ToString("O")
        });
    }
}).RequireApiScope(ApiScope.HealthRead);

// Legacy route kept as a permanent redirect after Backup and Restore were consolidated.
app.MapGet("/admin/db-restore", () => Results.Redirect("/admin/backup", permanent: true))
    .RequireAuthorization(AuthConstants.InteractiveAdminPolicy);

// ─────────────────────────────────────────────────────────────────
// V1 Blazor Admin UI — component routing with per-page auth
// MapRazorComponents without global RequireAuthorization so login
// is reachable; individual admin pages use [Authorize] attributes.
// ─────────────────────────────────────────────────────────────────
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// ─────────────────────────────────────────────────────────────────
// V1 Async Job API — no synchronous convenience route
// Requires API key authentication
// ─────────────────────────────────────────────────────────────────

static Guid? GetApiClientId(ClaimsPrincipal principal)
{
    var value = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    return Guid.TryParse(value, out var id) ? id : null;
}

static Guid? GetInteractiveAdminUserId(ClaimsPrincipal principal)
{
    var value = principal.FindFirst(AuthConstants.AdminUserIdClaim)?.Value;
    return Guid.TryParse(value, out var id) ? id : null;
}

static async Task RecordBackupAuditSafelyAsync(
    IAuditService auditService,
    AuditRecord record)
{
    try
    {
        await auditService.RecordAuditAsync(record, CancellationToken.None);
    }
    catch
    {
        // A database backup/restore result must not be changed by audit persistence.
    }
}

static string ResolveSourceIp(HttpContext context)
{
    // ForwardedHeadersMiddleware has already validated and applied trusted proxy headers.
    // Never parse the raw forwarding header in an endpoint or audit helper.
    return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}

static async Task RecordApiAccessAsync(
    IAuditService auditService,
    HttpContext httpContext,
    string eventType,
    string outcome,
    int httpStatus,
    Guid? jobId = null,
    string? clientCorrelationId = null,
    IReadOnlyDictionary<string, object?>? metadata = null,
    CancellationToken cancellationToken = default)
{
    var apiClientId = GetApiClientId(httpContext.User);
    await auditService.RecordAccessAsync(new AccessRecord(
        eventType,
        outcome,
        apiClientId.HasValue ? AuditActorTypes.ApiClient : AuditActorTypes.Anonymous,
        ActorApiClientId: apiClientId,
        SourceIp: ResolveSourceIp(httpContext),
        Endpoint: httpContext.Request.Path.Value,
        HttpMethod: httpContext.Request.Method,
        HttpStatus: httpStatus,
        JobId: jobId,
        ClientCorrelationId: clientCorrelationId,
        RequestId: Activity.Current?.Id ?? httpContext.TraceIdentifier,
        Metadata: metadata), cancellationToken);
}

// Admin audit export. The endpoint is separate from the interactive page so the
// browser can download the response directly without sending a 10,000-row
// payload through the Blazor circuit.
app.MapGet("/admin/audit/export", async (
    HttpRequest request,
    HttpResponse response,
    SealForgeDbContext db,
    CancellationToken ct) =>
{
    var startDate = request.Query["startDate"].ToString();
    var endDate = request.Query["endDate"].ToString();

    // Keep legacy from/to callers compatible while exposing the documented
    // startDate/endDate REST contract.
    if (string.IsNullOrWhiteSpace(startDate))
        startDate = request.Query["from"].ToString();
    if (string.IsNullOrWhiteSpace(endDate))
        endDate = request.Query["to"].ToString();

    if (!AuditLogExportQuery.TryParse(
            request.Query["format"].ToString(),
            startDate,
            endDate,
            request.Query["eventType"].ToString(),
            request.Query["outcome"].ToString(),
            request.Query["actor"].ToString(),
            request.Query["limit"].ToString(),
            request.Query["offset"].ToString(),
            out var exportQuery,
            out var validationError))
    {
        return Results.BadRequest(new { error = validationError });
    }

    var validatedQuery = exportQuery!;
    IReadOnlyCollection<Guid> actorUserIds = Array.Empty<Guid>();
    IReadOnlyCollection<Guid> actorApiClientIds = Array.Empty<Guid>();
    if (validatedQuery.Actor is { } actor)
    {
        var actorNeedle = actor.ToLower();
        actorUserIds = await db.Users.AsNoTracking()
            .Where(user => user.DisplayName.ToLower().Contains(actorNeedle))
            .Select(user => user.Id)
            .ToListAsync(ct);
        actorApiClientIds = await db.ApiClients.AsNoTracking()
            .Where(client => client.Name.ToLower().Contains(actorNeedle))
            .Select(client => client.Id)
            .ToListAsync(ct);
    }

    var auditEvents = await validatedQuery
        .ApplyTo(db.AuditEvents.AsNoTracking(), actorUserIds, actorApiClientIds)
        // Defense in depth: no future query change may exceed the hard export cap.
        .Take(AuditLogExportFormatter.MaxExportRecords)
        .ToListAsync(ct);

    var content = validatedQuery.Format == "csv"
        ? AuditLogExportFormatter.ToCsv(auditEvents)
        : AuditLogExportFormatter.ToJson(auditEvents);
    var contentType = validatedQuery.Format == "csv"
        ? "text/csv; charset=utf-8"
        : "application/json; charset=utf-8";
    var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    response.Headers.CacheControl = "no-store";
    response.Headers["X-Content-Type-Options"] = "nosniff";
    response.Headers["X-Audit-Export-Limit"] = validatedQuery.Limit.ToString(CultureInfo.InvariantCulture);
    response.Headers["X-Audit-Export-Offset"] = validatedQuery.Offset.ToString(CultureInfo.InvariantCulture);
    response.Headers["X-Audit-Export-Returned"] = auditEvents.Count.ToString(CultureInfo.InvariantCulture);
    return Results.File(
        Encoding.UTF8.GetBytes(content),
        contentType,
        $"audit-log-{timestamp}.{validatedQuery.Format}");
}).RequireAuthorization(AuthConstants.InteractiveAdminPolicy);

// Admin-only read-only trust bundle summary. The worker serves the data from
// its internal status API (shared-secret protected); this endpoint restricts
// it to interactive admins. Never exposed through public API scopes.
app.MapGet("/admin/trust-bundle", async (
    HttpResponse response,
    TrustBundleStatusService trustBundleService,
    CancellationToken ct) =>
{
    response.Headers.CacheControl = "no-store";
    var summary = await trustBundleService.GetSummaryAsync(ct);
    return Results.Ok(summary);
}).RequireAuthorization(AuthConstants.InteractiveAdminPolicy);

var v1Api = app.MapGroup("/api/v1")
    .RequireAuthorization(AuthConstants.ApiClientPolicy);

// API clients enumerate only their own usable permissions; IDs are never inferred during submission.
v1Api.MapGet("/signing-permissions", async (HttpContext context, SealForgeDbContext db,
    ISigningPermissionAuthorizationService permissions, CancellationToken ct) =>
{
    if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var clientId)) return Results.Forbid();
    var ids = await db.SigningAssignments.AsNoTracking().Where(p => p.ApiClientId == clientId && p.Enabled)
        .Select(p => p.Id).ToListAsync(ct);
    var allowed = new List<object>();
    foreach (var id in ids)
    {
        var decision = await permissions.AuthorizeAsync(id, null, clientId, ct);
        if (decision.IsAuthorized) allowed.Add(new { assignmentId = id, name = decision.Assignment!.Name,
            certificateLabel = decision.Certificate!.Label, certificateThumbprint = decision.Certificate.Thumbprint });
    }
    return Results.Ok(allowed);
}).RequireApiScope(ApiScope.Submit).WithName("ListSigningPermissions");

// POST /api/v1/signing-jobs — submit a new signing job via multipart form
v1Api.MapPost("/signing-jobs", async (
    HttpRequest request,
    HttpContext httpContext,
    IAuditService auditService,
    SealForgeDbContext db,
    IArtifactStorage storage,
    IArtifactTypeDetector detector,
    ISigningPermissionAuthorizationService permissions,
    ITlsCertificateMetadataService tlsMetadata,
    CancellationToken ct) =>
{
    // ── TLS Fingerprint Blocker Check ────────────────────────
    // If the TLS certificate has changed after startup, block new
    // signing job submissions until Web/API is restarted.
    var tlsStatus = tlsMetadata.GetStatus();
    if (tlsStatus.FingerprintChanged)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Denied, 503,
            metadata: new Dictionary<string, object?> { ["reason"] = "TLS fingerprint blocker active" }, cancellationToken: ct);
        return Results.Json(
            new { error = tlsStatus.BlockerMessage },
            statusCode: 503);
    }
    if (!request.HasFormContentType)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 400,
            metadata: new Dictionary<string, object?> { ["reason"] = "Expected multipart/form-data" }, cancellationToken: ct);
        return Results.BadRequest(new { error = "Expected multipart/form-data." });
    }

    var form = await request.ReadFormAsync(ct);
    var file = form.Files["artifact"];
    var clientCorrelationId = form["clientCorrelationId"].FirstOrDefault();
    if (form["assignmentId"].Count != 1 || !Guid.TryParse(form["assignmentId"][0], out var assignmentId) || assignmentId == Guid.Empty)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Denied, 400,
            metadata: new Dictionary<string, object?> { ["reason"] = "An explicit assignmentId is required" }, cancellationToken: ct);
        return Results.BadRequest(new { error = "An explicit assignmentId is required." });
    }
    Guid? apiClientId = Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var clientId) ? clientId : null;
    var permission = await permissions.AuthorizeAsync(assignmentId, null, apiClientId, ct);
    if (!permission.IsAuthorized)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Denied, 403,
            metadata: new Dictionary<string, object?> { ["reason"] = "Signing permission denied", ["assignmentId"] = assignmentId }, cancellationToken: ct);
        return Results.Forbid();
    }

    if (file == null || file.Length == 0)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 400,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Artifact file is required" }, cancellationToken: ct);
        return Results.BadRequest(new { error = "Artifact file is required." });
    }

    // ── Upload Size Enforcement ─────────────────────────────
    if (file.Length > maxUploadSizeBytes)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 413,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Artifact exceeds maximum upload size", ["artifactLength"] = file.Length }, cancellationToken: ct);
        return Results.Json(new { error = $"Artifact size ({file.Length:N0} bytes) exceeds the configured maximum upload size ({maxUploadSizeBytes:N0} bytes)." }, statusCode: 413);
    }

    // ── Storage Capacity Check ──────────────────────────────
    // v1 rule: require at least 2 * uploaded artifact size + 64 MiB available
    const long overheadBytes = 64L * 1024 * 1024; // 64 MiB
    var requiredCapacity = (file.Length * 2) + overheadBytes;
    var availableSpace = await storage.GetAvailableFreeSpaceAsync(ct);
    if (availableSpace < requiredCapacity)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 507,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Insufficient storage capacity", ["artifactLength"] = file.Length }, cancellationToken: ct);
        return Results.Json(new { error = "Insufficient storage capacity to process this artifact." }, statusCode: 507);
    }

    // Store the uploaded input artifact first
    await using var uploadStream = file.OpenReadStream();
    var inputArtifactReference = await storage.StoreInputAsync(uploadStream, file.FileName, ct);

    // Detect and validate artifact type from stored file content
    ArtifactType artifactType;
    try
    {
        var storedPath = await storage.PrepareForProcessingAsync(inputArtifactReference, ct);
        await using var storedStream = new FileStream(storedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var detection = await detector.DetectAsync(file.FileName, storedStream, ct);

        if (!detection.IsSuccess)
        {
            // Detection failed — clean up stored file and return appropriate error
            await storage.DeleteAsync(inputArtifactReference, ct);
            var statusCode = detection.ErrorKind == DetectionErrorKind.UnsupportedType ? 415 : 400;
            await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, statusCode,
                clientCorrelationId: clientCorrelationId,
                metadata: new Dictionary<string, object?> { ["reason"] = detection.ErrorKind.ToString(), ["fileName"] = file.FileName }, cancellationToken: ct);
            return detection.ErrorKind switch
            {
                DetectionErrorKind.UnsupportedType => Results.Json(new { error = detection.ErrorDetail }, statusCode: 415),
                DetectionErrorKind.ContentMismatch => Results.BadRequest(new { error = detection.ErrorDetail }),
                _ => Results.BadRequest(new { error = detection.ErrorDetail })
            };
        }

        artifactType = detection.DetectedType!.Value;
    }
    catch (OperationCanceledException)
    {
        // Clean up before propagating cancellation — do not swallow
        await storage.DeleteAsync(inputArtifactReference, CancellationToken.None);
        throw;
    }
    catch (FileNotFoundException)
    {
        await storage.DeleteAsync(inputArtifactReference, CancellationToken.None);
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 500,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Stored artifact not found" }, cancellationToken: CancellationToken.None);
        return Results.Problem("Stored artifact could not be found for type detection.");
    }
    catch (DirectoryNotFoundException)
    {
        await storage.DeleteAsync(inputArtifactReference, CancellationToken.None);
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 500,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Stored artifact directory not found" }, cancellationToken: CancellationToken.None);
        return Results.Problem("Stored artifact could not be found for type detection.");
    }
    catch (Exception)
    {
        await storage.DeleteAsync(inputArtifactReference, CancellationToken.None);
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Failure, 500,
            clientCorrelationId: clientCorrelationId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Unexpected artifact processing error" }, cancellationToken: CancellationToken.None);
        return Results.Problem("An unexpected error occurred while processing the artifact.");
    }

    var currentPermission = await permissions.AuthorizeAsync(assignmentId, null, apiClientId, ct);
    if (!currentPermission.IsAuthorized || currentPermission.Assignment!.Revision != permission.Assignment!.Revision)
    {
        await storage.DeleteAsync(inputArtifactReference, CancellationToken.None);
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Denied, 403,
            metadata: new Dictionary<string, object?> { ["reason"] = "Signing permission changed during upload" }, cancellationToken: ct);
        return Results.Forbid();
    }
    var job = new SigningJob(
        Guid.NewGuid().ToString("N"),
        file.FileName,
        artifactType,
        clientCorrelationId);

    job.BindPermission(currentPermission.Assignment!, currentPermission.Certificate!, currentPermission.Certificate!.RegisteredToken);
    job.SetInputArtifactReference(inputArtifactReference);
    job.Enqueue();

    db.SigningJobs.Add(job);
    await db.SaveChangesAsync(ct);

    var response = new SigningJobStatusResponse(
        job.Id,
        job.Status.ToString(),
        job.FileName,
        job.ArtifactType.ToString(),
        job.ClientCorrelationId,
        job.CreatedAt,
        null,
        null,
        null);

    await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobSubmit, AuditOutcomes.Success, 201,
        jobId: job.Id,
        clientCorrelationId: job.ClientCorrelationId,
        metadata: new Dictionary<string, object?>
        {
            ["fileName"] = job.FileName,
            ["artifactType"] = job.ArtifactType.ToString()
        }, cancellationToken: ct);

    return Results.Created($"/api/v1/signing-jobs/{job.Id}", response);
})
.RequireApiScope(ApiScope.Submit)
.WithName("SubmitSigningJob");

// GET /api/v1/signing-jobs/{jobId} — get job status
v1Api.MapGet("/signing-jobs/{jobId:guid}", async (
    Guid jobId,
    HttpContext httpContext,
    IAuditService auditService,
    SealForgeDbContext db,
    CancellationToken ct) =>
{
    var job = await db.SigningJobs.FindAsync(new object[] { jobId }, ct);
    var ownsJob = Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) &&
        job?.ApiClientId == ownerId && job.UserId is null;
    if (job == null || !ownsJob)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobStatus, AuditOutcomes.NotFound, 404,
            jobId: jobId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Signing job not found" }, cancellationToken: ct);
        return Results.NotFound(new { error = "Signing job not found." });
    }

    var response = new SigningJobStatusResponse(
        job.Id,
        job.Status.ToString(),
        job.FileName,
        job.ArtifactType.ToString(),
        job.ClientCorrelationId,
        job.CreatedAt,
        job.CompletedAt,
        job.FailureReason,
        job.ErrorCode);

    await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobStatus, AuditOutcomes.Success, 200,
        jobId: job.Id,
        clientCorrelationId: job.ClientCorrelationId,
        metadata: new Dictionary<string, object?> { ["status"] = job.Status.ToString() }, cancellationToken: ct);

    return Results.Ok(response);
})
.RequireApiScope(ApiScope.Status)
.WithName("GetSigningJobStatus");

// GET /api/v1/signing-jobs/{jobId}/download — download signed artifact
v1Api.MapGet("/signing-jobs/{jobId:guid}/download", async (
    Guid jobId,
    HttpContext httpContext,
    IAuditService auditService,
    SealForgeDbContext db,
    DownloadGate downloadGate,
    IArtifactStorage storage,
    IRuntimeConfigurationService runtimeConfiguration,
    CancellationToken ct) =>
{
    var job = await db.SigningJobs.FindAsync(new object[] { jobId }, ct);
    var ownsJob = Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId) &&
        job?.ApiClientId == ownerId && job.UserId is null;
    if (job == null || !ownsJob)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.ArtifactDownload, AuditOutcomes.NotFound, 404,
            jobId: jobId,
            metadata: new Dictionary<string, object?> { ["reason"] = "Signing job not found" }, cancellationToken: ct);
        return Results.NotFound(new { error = "Signing job not found." });
    }

    var gateResult = downloadGate.CanDownload(job.Status);
    if (!gateResult.IsAllowed)
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.ArtifactDownload, AuditOutcomes.Denied, 403,
            jobId: job.Id,
            clientCorrelationId: job.ClientCorrelationId,
            metadata: new Dictionary<string, object?> { ["status"] = job.Status.ToString(), ["reason"] = "Download gate denied" }, cancellationToken: ct);
        return Results.Forbid();
    }

    if (string.IsNullOrEmpty(job.OutputArtifactReference))
    {
        await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.ArtifactDownload, AuditOutcomes.NotFound, 404,
            jobId: job.Id,
            clientCorrelationId: job.ClientCorrelationId,
            metadata: new Dictionary<string, object?> { ["status"] = job.Status.ToString(), ["reason"] = "Output artifact not available" }, cancellationToken: ct);
        return Results.NotFound(new { error = "Artifact not available." });
    }

    var stream = await storage.RetrieveAsync(job.OutputArtifactReference, ct);

    // Track download with the live per-job post-download retention policy.
    var runtime = await runtimeConfiguration.RefreshAsync(ct);
    job.MarkDownloaded(runtime.PerJobPostDownloadExpiry);
    await db.SaveChangesAsync(ct);

    await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.ArtifactDownload, AuditOutcomes.Success, 200,
        jobId: job.Id,
        clientCorrelationId: job.ClientCorrelationId,
        metadata: new Dictionary<string, object?> { ["fileName"] = job.FileName }, cancellationToken: ct);

    return Results.File(stream, "application/octet-stream", job.FileName);
})
.RequireApiScope(ApiScope.Download)
.WithName("DownloadSignedArtifact");

// GET /admin/backup/download — create a temporary PostgreSQL custom dump
// and stream it directly to the authenticated admin browser.
app.MapGet("/admin/backup/download", async (
    HttpContext httpContext,
    PostgreSqlBackupRestoreService backupRestoreService,
    IAuditService auditService,
    CancellationToken ct) =>
{
    PostgreSqlBackupArtifact? artifact = null;
    try
    {
        artifact = await backupRestoreService.CreateBackupAsync(ct);
        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlBackupCreated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: GetInteractiveAdminUserId(httpContext.User),
            Metadata: new Dictionary<string, object?>
            {
                ["fileName"] = artifact.FileName,
                ["fileSize"] = artifact.Length
            }));

        var stream = artifact.OpenReadStream();
        httpContext.Response.OnCompleted(async () => await artifact.DisposeAsync());
        return Results.File(stream, "application/octet-stream", artifact.FileName);
    }
    catch (PostgreSqlBackupRestoreTimeoutException ex)
    {
        if (artifact is not null)
            await artifact.DisposeAsync();

        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlBackupFailed,
            AuditOutcomes.Failure,
            AuditActorTypes.AdminUser,
            ActorUserId: GetInteractiveAdminUserId(httpContext.User),
            Metadata: new Dictionary<string, object?> { ["timedOut"] = true }));
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (PostgreSqlBackupRestoreException ex)
    {
        if (artifact is not null)
            await artifact.DisposeAsync();

        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlBackupFailed,
            AuditOutcomes.Failure,
            AuditActorTypes.AdminUser,
            ActorUserId: GetInteractiveAdminUserId(httpContext.User),
            Metadata: new Dictionary<string, object?> { ["timedOut"] = false }));
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch (Exception)
    {
        if (artifact is not null)
            await artifact.DisposeAsync();

        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlBackupFailed,
            AuditOutcomes.Failure,
            AuditActorTypes.AdminUser,
            ActorUserId: GetInteractiveAdminUserId(httpContext.User)));
        return Results.Problem(
            "PostgreSQL backup could not be created.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
})
.RequireAuthorization(AuthConstants.InteractiveAdminPolicy)
.WithName("CreatePostgreSqlBackup");

// POST /admin/restore — upload a custom-format PostgreSQL dump and restore it
// while the rest of the application is in maintenance mode.
app.MapPost("/admin/restore", async (
    HttpRequest request,
    HttpContext httpContext,
    PostgreSqlBackupRestoreService backupRestoreService,
    MaintenanceModeService maintenanceMode,
    IAuditService auditService,
    CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Expected a multipart/form-data restore upload." });

    var form = await request.ReadFormAsync(ct);
    var restoreFile = form.Files["restoreFile"];
    if (restoreFile is null || restoreFile.Length == 0)
        return Results.BadRequest(new { error = "A non-empty .dump restore file is required." });

    if (!string.Equals(Path.GetExtension(restoreFile.FileName), ".dump", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "Only custom-format .dump restore files are accepted." });

    if (restoreFile.Length > backupRestoreService.Options.MaxRestoreBytes)
    {
        return Results.Json(
            new { error = "The restore file exceeds the configured maximum size." },
            statusCode: StatusCodes.Status413PayloadTooLarge);
    }

    IDisposable? maintenanceLease = null;
    var restoreAuditStarted = false;
    var restoreAuditRecorded = false;
    var adminUserId = GetInteractiveAdminUserId(httpContext.User);

    try
    {
        maintenanceLease = maintenanceMode.Enter("PostgreSQL restore");
        restoreAuditStarted = true;
        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlRestoreStarted,
            AuditOutcomes.Started,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["fileName"] = restoreFile.FileName,
                ["fileSize"] = restoreFile.Length
            }));

        await using var input = restoreFile.OpenReadStream();
        var result = await backupRestoreService.RestoreAsync(input, restoreFile.FileName, ct);
        if (result.Succeeded)
        {
            await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
                "PostgreSqlBackupRestore",
                AuditEventTypes.PostgreSqlRestoreSucceeded,
                AuditOutcomes.Success,
                AuditActorTypes.AdminUser,
                ActorUserId: adminUserId));
            restoreAuditRecorded = true;
            return Results.Ok(new { message = "PostgreSQL restore completed successfully." });
        }

        await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
            "PostgreSqlBackupRestore",
            AuditEventTypes.PostgreSqlRestoreFailed,
            AuditOutcomes.Failure,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["timedOut"] = result.TimedOut
            }));
        restoreAuditRecorded = true;

        return Results.Json(
            new { error = result.ErrorMessage ?? "PostgreSQL restore failed." },
            statusCode: result.TimedOut
                ? StatusCodes.Status504GatewayTimeout
                : StatusCodes.Status422UnprocessableEntity);
    }
    catch (InvalidOperationException) when (maintenanceLease is null)
    {
        return Results.Conflict(new { error = "A maintenance operation is already in progress." });
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
        throw;
    }
    catch
    {
        if (restoreAuditStarted && !restoreAuditRecorded)
        {
            await RecordBackupAuditSafelyAsync(auditService, new AuditRecord(
                "PostgreSqlBackupRestore",
                AuditEventTypes.PostgreSqlRestoreFailed,
                AuditOutcomes.Failure,
                AuditActorTypes.AdminUser,
                ActorUserId: adminUserId));
        }

        return Results.Problem(
            "PostgreSQL restore could not be completed.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    finally
    {
        maintenanceLease?.Dispose();
    }
})
.RequireAuthorization(AuthConstants.InteractiveAdminPolicy)
.WithName("RestorePostgreSqlBackup");

// ── Rate Limit Admin Endpoints ────────────────────────────────────
// GET /admin/rate-limits — returns list of blocked IPs, active user locks,
// and password reset rate limit entries.
app.MapGet("/admin/rate-limits", (
    IInteractiveLoginRateLimiter rateLimiter,
    IPasswordResetRateLimiter passwordResetRateLimiter) =>
{
    var loginEntries = rateLimiter.GetAllBlockedEntries()
        .Select(e => new
        {
            key = e.Key,
            type = e.Type.ToString(),
            blockedUntil = e.BlockedUntil,
            failureCount = e.FailureCount
        })
        .OrderByDescending(e => e.blockedUntil)
        .ToList();

    var passwordResetEntries = passwordResetRateLimiter.GetAllEntries()
        .Select(e => new
        {
            ip = e.Ip,
            type = e.Type.ToString(),
            blockedUntil = e.BlockedUntil,
            failureCount = e.FailureCount
        })
        .OrderByDescending(e => e.blockedUntil)
        .ToList();

    return Results.Ok(new { entries = loginEntries, passwordResetEntries });
})
.RequireAuthorization(AuthConstants.InteractiveAdminPolicy)
.WithName("GetRateLimits");

// POST /admin/rate-limits/unlock — manually unlock a blocked IP or username.
// Unlocking weakens an active brute-force protection, so it requires a fresh
// MFA step-up: the admin policy only proves MFA at sign-in.
app.MapPost("/admin/rate-limits/unlock", async (
    HttpRequest request,
    HttpContext httpContext,
    IRateLimitBlockPersistence blockPersistence,
    InteractiveMfaFreshnessService mfaFreshness) =>
{
    if (!mfaFreshness.CheckFreshness(httpContext.User).IsFresh)
    {
        return Results.Problem(
            "Fresh MFA verification is required to unlock a rate limit.",
            statusCode: StatusCodes.Status403Forbidden);
    }

    UnlockRequest? body;
    try
    {
        body = await request.ReadFromJsonAsync<UnlockRequest>();
    }
    catch
    {
        return Results.BadRequest(new { error = "Invalid JSON body. Expected {\"type\": \"ip\"|\"username\"|\"consume\"|\"generate\", \"value\": \"...\"}." });
    }

    if (body is null || string.IsNullOrWhiteSpace(body.Value))
        return Results.BadRequest(new { error = "Both 'type' and 'value' are required." });

    var parsedAsLogin = Enum.TryParse<BlockedEntryType>(body.Type, ignoreCase: true, out var entryType);
    var parsedAsReset = Enum.TryParse<PasswordResetLimitType>(body.Type, ignoreCase: true, out var resetType);

    if (!parsedAsLogin && !parsedAsReset)
        return Results.BadRequest(new { error = "Type must be 'ip', 'username', 'consume', or 'generate'." });

    var kind = parsedAsLogin
        ? entryType == BlockedEntryType.Ip ? RateLimitKind.LoginIp : RateLimitKind.LoginUsername
        : resetType == PasswordResetLimitType.Consume
            ? RateLimitKind.PasswordResetConsume
            : RateLimitKind.PasswordResetGenerate;

    var adminUserId = GetInteractiveAdminUserId(httpContext.User)?.ToString();
    var sourceIp = ResolveSourceIp(httpContext);

    // The persisted-row delete and its audit event commit in one transaction.
    // Persistence holds its write lock, so an in-flight block write cannot
    // recreate the row after this delete. Local memory is unlocked only after
    // that commit succeeds.
    await blockPersistence.UnlockAsync(
        kind,
        body.Value,
        new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.LoginRateLimitUnlocked,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: Guid.TryParse(adminUserId, out var actorId) ? actorId : null,
            SourceIp: sourceIp,
            Metadata: new Dictionary<string, object?>
            {
                ["UnlockedKey"] = body.Value,
                ["EntryType"] = body.Type.ToLowerInvariant(),
                ["AdminUserId"] = adminUserId,
                ["Timestamp"] = DateTimeOffset.UtcNow
            }));

    return Results.Ok(new { message = $"Unlocked {body.Type}: {body.Value}" });
})
.RequireAuthorization(AuthConstants.InteractiveAdminPolicy)
.WithName("UnlockRateLimit");

// ── Auth Endpoints (Blazor Server SignIn/SignOut workaround) ────
// Blazor Server interactive components cannot call HttpContext.SignInAsync
// because the response has already started. These endpoints are called
// via Navigation.NavigateTo(forceLoad=true) from the login/mfa pages.
app.MapGet("/auth/signin", async (
    HttpContext httpContext,
    LoginResultCache cache,
    SessionManagementService sessionManagement,
    IRuntimeConfigurationService runtimeConfiguration,
    string nonce,
    string? destination) =>
{
    var principal = cache.Consume(nonce);
    if (principal == null)
    {
        return Results.Redirect("/login?error=expired");
    }

    var runtime = await runtimeConfiguration.RefreshAsync(httpContext.RequestAborted);
    sessionManagement.RegisterSession(principal);

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        InteractiveLoginService.CreateSessionProperties(
            absoluteLifetime: runtime.SessionAbsoluteLifetime));

    return Results.Redirect(destination ?? "/");
});

app.MapPost("/auth/mfa-reverify", async (
    HttpContext httpContext,
    MfaReVerificationService mfaReVerificationService,
    MfaReVerificationTicketStore ticketStore,
    SessionManagementService sessionManagement,
    IRuntimeConfigurationService runtimeConfiguration,
    MfaReVerificationRequest request,
    CancellationToken cancellationToken) =>
{
    var result = await mfaReVerificationService.VerifyAsync(
        httpContext.User,
        request.Code,
        cancellationToken);

    if (result.IsAccepted)
    {
        var verifiedAt = result.VerifiedAt ?? DateTimeOffset.UtcNow;
        var refreshedPrincipal = MfaReVerificationService.RefreshMfaFreshnessClaim(
            httpContext.User,
            verifiedAt);
        SessionManagementService.RefreshLastActivityClaim(refreshedPrincipal, verifiedAt);

        var runtime = await runtimeConfiguration.RefreshAsync(cancellationToken);
        sessionManagement.RegisterSession(refreshedPrincipal);

        await httpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            refreshedPrincipal,
            MfaReVerificationService.CreateSessionProperties(
                refreshedPrincipal,
                runtime.SessionAbsoluteLifetime));
        ticketStore.MarkVerified(refreshedPrincipal, verifiedAt);

        return Results.Ok(new MfaReVerificationClientResult(
            Success: true,
            Terminated: false,
            Attempt: 0,
            AttemptsRemaining: MfaReVerificationService.MaxAttempts,
            Message: "MFA verification accepted."));
    }

    if (result.ShouldTerminateSession)
    {
        ticketStore.Remove(httpContext.User);
        RevokeSessionIfAuthenticated(httpContext.User,
            httpContext.RequestServices.GetRequiredService<ISessionActivityStore>(),
            "mfa-reverify-rate-limited");
        await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Json(
            new MfaReVerificationClientResult(
                Success: false,
                Terminated: true,
                Attempt: result.AttemptCount,
                AttemptsRemaining: 0,
                Message: "Session terminated — too many invalid attempts."),
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    if (result.Outcome == MfaReVerificationOutcome.SessionUnavailable)
    {
        return Results.Json(
            new MfaReVerificationClientResult(
                Success: false,
                Terminated: true,
                Attempt: result.AttemptCount,
                AttemptsRemaining: 0,
                Message: "Session unavailable. Please sign in again."),
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var message = result.Outcome == MfaReVerificationOutcome.CredentialUnavailable
        ? "MFA credential is unavailable."
        : $"Invalid code. Attempt {result.AttemptCount}/{MfaReVerificationService.MaxAttempts}.";
    return Results.Ok(new MfaReVerificationClientResult(
        Success: false,
        Terminated: false,
        Attempt: result.AttemptCount,
        AttemptsRemaining: result.AttemptsRemaining,
        Message: message));
})
.RequireAuthorization(AuthConstants.InteractiveUserPolicy)
.WithName("MfaReVerification");

app.MapGet("/auth/mfa-reenroll-complete", async (
    HttpContext httpContext,
    SealForgeDbContext db,
    SessionManagementService sessionManagement,
    IRuntimeConfigurationService runtimeConfiguration) =>
{
    var currentPrincipal = httpContext.User;
    if (currentPrincipal.Identity?.IsAuthenticated != true ||
        !currentPrincipal.HasClaim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodInteractive))
    {
        return Results.Redirect("/login");
    }

    var userIdValue = currentPrincipal.FindFirst(AuthConstants.AdminUserIdClaim)?.Value;
    if (!Guid.TryParse(userIdValue, out var userId))
    {
        return Results.Redirect("/login");
    }

    var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.Enabled);
    var mfaState = user == null
        ? null
        : await db.MfaStates.FirstOrDefaultAsync(ms => ms.UserId == userId);
    if (user == null ||
        mfaState == null ||
        !mfaState.Enrolled ||
        mfaState.ResetRequired ||
        mfaState.RecoveryCodeReenrollRequired)
    {
        return Results.Redirect("/login");
    }

    // The recovery session intentionally has no MFA/admin claims. Re-issue the
    // cookie only after the newly enrolled TOTP has been verified and persisted.
    var claims = currentPrincipal.Claims
        .Where(claim =>
            claim.Type != AuthConstants.MfaAuthenticatedClaim &&
            claim.Type != AuthConstants.MfaVerifiedAtClaim &&
            claim.Type != AuthConstants.AdminRoleClaim)
        .ToList();
    var now = DateTimeOffset.UtcNow;
    claims.Add(new(AuthConstants.MfaStateIdClaim, mfaState.Id.ToString()));
    claims.Add(new(AuthConstants.MfaAuthenticatedClaim, AuthConstants.MfaAuthenticatedValue));
    claims.Add(new(AuthConstants.MfaVerifiedAtClaim, now.ToString("O")));
    if (user.IsAdmin)
    {
        claims.Add(new(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue));
    }

    var upgradedPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        claims,
        CookieAuthenticationDefaults.AuthenticationScheme));

    var runtime = await runtimeConfiguration.RefreshAsync(httpContext.RequestAborted);
    sessionManagement.RegisterSession(upgradedPrincipal);

    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        upgradedPrincipal,
        InteractiveLoginService.CreateSessionProperties(
            absoluteLifetime: runtime.SessionAbsoluteLifetime));

    return Results.Redirect("/dashboard");
});

app.MapGet("/auth/signout", async (
    HttpContext httpContext,
    MfaReVerificationTicketStore ticketStore,
    ISessionActivityStore sessionStore) =>
{
    ticketStore.Remove(httpContext.User);
    RevokeSessionIfAuthenticated(httpContext.User, sessionStore, "signout");
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

// ── Session-ended endpoint (full-load sign-out from circuit revalidation) ──
// Hit by the session coordinator after the revalidating provider detects a dead
// session. Calls SignOutAsync to clear the cookie server-side, then redirects to
// /login with the reason so the login page can surface a contextual message.
app.MapGet("/auth/session-ended", async (
    HttpContext httpContext,
    MfaReVerificationTicketStore ticketStore,
    ISessionActivityStore sessionStore,
    [FromQuery] string? reason) =>
{
    ticketStore.Remove(httpContext.User);
    RevokeSessionIfAuthenticated(httpContext.User, sessionStore, "session-ended");
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

    var redirectReason = !string.IsNullOrWhiteSpace(reason)
        ? Uri.EscapeDataString(reason)
        : "session-ended";
    return Results.Redirect($"/login?reason={redirectReason}");
});

// ── Activity signal endpoint (browser event observer) ────────────
app.MapPost("/auth/activity", (
    HttpContext httpContext,
    ISessionActivityStore sessionStore) =>
{
    var sid = httpContext.User?.FindFirst(AuthConstants.SessionIdClaim)?.Value;
    if (string.IsNullOrWhiteSpace(sid))
    {
        return Results.Ok(); // Not authenticated — silently ignore
    }

    sessionStore.RecordActivity(sid, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(20));
    return Results.Ok();
});

// ── Session deadlines endpoint (header status UI) ──────────────────
// Returns server-authoritative deadline timestamps. The client computes
// countdowns locally but deadlines are always from the server.
app.MapGet("/auth/session-deadlines", async (
    HttpContext httpContext,
    SessionManagementService sessionManagement,
    IRuntimeConfigurationService runtimeConfiguration,
    CancellationToken cancellationToken) =>
{
    var user = httpContext.User;
    if (user?.Identity?.IsAuthenticated != true)
    {
        return Results.Json(new SessionDeadlinesResponse(
            AbsoluteDeadline: null,
            IdleDeadline: null,
            MfaDeadline: null,
            EffectiveDeadline: null,
            IsRevoked: false),
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var runtime = await runtimeConfiguration.RefreshAsync(cancellationToken);
    var now = DateTimeOffset.UtcNow;
    var deadlines = sessionManagement.GetDeadlines(user, now);

    if (deadlines is null)
    {
        return Results.Json(new SessionDeadlinesResponse(
            AbsoluteDeadline: null,
            IdleDeadline: null,
            MfaDeadline: null,
            EffectiveDeadline: null,
            IsRevoked: false),
            statusCode: StatusCodes.Status200OK);
    }

    // Populate MFA deadline from the claim
    var mfaDeadline = ResolveMfaDeadline(user, runtime.MfaFreshnessWindow);

    var effective = sessionManagement.GetEffectiveDeadline(user, now);

    return Results.Ok(new SessionDeadlinesResponse(
        AbsoluteDeadline: deadlines.AbsoluteDeadline,
        IdleDeadline: deadlines.IdleDeadline,
        MfaDeadline: mfaDeadline,
        EffectiveDeadline: effective,
        IsRevoked: deadlines.IsRevoked));
})
.RequireAuthorization(AuthConstants.InteractiveUserPolicy)
.WithName("SessionDeadlines");

// ── Session continue endpoint (idle warning dialog) ──────────────────
// Called by the idle warning dialog's Continue button. The server makes
// the decision; the client makes NO timestamp choices.
app.MapPost("/auth/session-continue", async (
    HttpContext httpContext,
    SessionManagementService sessionManagement,
    IRuntimeConfigurationService runtimeConfiguration,
    CancellationToken cancellationToken) =>
{
    var user = httpContext.User;
    if (user?.Identity?.IsAuthenticated != true)
        return Results.Json(new { accepted = false }, statusCode: StatusCodes.Status401Unauthorized);

    await runtimeConfiguration.RefreshAsync(cancellationToken);
    var now = DateTimeOffset.UtcNow;
    // Security stamp is validated separately by the revalidating provider;
    // the continue endpoint only checks session lifecycle.
    var accepted = sessionManagement.TryContinue(user, now, securityStampValid: true);

    return accepted
        ? Results.Ok(new { accepted = true })
        : Results.Json(new { accepted = false }, statusCode: StatusCodes.Status403Forbidden);
})
.RequireAuthorization(AuthConstants.InteractiveUserPolicy)
.WithName("SessionContinue");

// Password changes are also available as a small JSON endpoint for clients that
// are not running inside the Blazor circuit. The profile page calls AccountService
// directly so it does not create a loopback HTTP request from the server circuit.
app.MapPost(AccountService.ChangePasswordEndpoint, async (
    HttpContext httpContext,
    ChangePasswordRequest request,
    AccountService accountService,
    CancellationToken cancellationToken) =>
{
    var result = await accountService.ChangePasswordAsync(
        httpContext.User,
        request.CurrentPassword,
        request.NewPassword,
        cancellationToken);

    return result.Success
        ? Results.Ok(new { message = "Password changed successfully. Please sign in again." })
        : Results.BadRequest(new { error = result.FailureReason });
})
.RequireAuthorization(AuthConstants.InteractiveUserPolicy)
.WithName("ChangePassword");

// ── Health Check Endpoints ────────────────────────────────────────
// ── Command-mode: recover-admin ──────────────────────────────────
// If the first argument is "recover-admin", run in command mode and exit
// without starting the web server.
if (args.Length > 0 && args[0].Equals("recover-admin", StringComparison.OrdinalIgnoreCase))
{
    var commandLogger = app.Services.GetRequiredService<ILoggerFactory>()
        .CreateLogger("AdminRecoveryCommand");
    var exitCode = await AdminRecoveryCommand.RunAsync(args, app.Services, commandLogger);
    return exitCode;
}

app.Run();
return 0;

/// <summary>
/// Resolves the MFA freshness deadline from the principal's claims.
/// Returns null when MFA is not authenticated or the claim is missing/invalid.
/// </summary>
static DateTimeOffset? ResolveMfaDeadline(
    ClaimsPrincipal principal,
    TimeSpan? freshnessWindow = null)
{
    var mfaAuthValue = principal.FindFirst(AuthConstants.MfaAuthenticatedClaim)?.Value;
    if (!string.Equals(mfaAuthValue, AuthConstants.MfaAuthenticatedValue, StringComparison.Ordinal))
        return null;

    var rawValue = principal.FindFirst(AuthConstants.MfaVerifiedAtClaim)?.Value;
    if (string.IsNullOrWhiteSpace(rawValue))
        return null;

    if (!DateTimeOffset.TryParse(
            rawValue,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var verifiedAt))
        return null;

    return verifiedAt.Add(freshnessWindow ?? AuthConstants.HighRiskActionMfaFreshnessWindow);
}

/// <summary>
/// Revokes the session in the activity store when the user signs out, is disabled,
/// or their security stamp is rotated.
/// </summary>
static void RevokeSessionIfAuthenticated(
    ClaimsPrincipal? principal,
    ISessionActivityStore sessionStore,
    string reason)
{
    var sid = principal?.FindFirst(AuthConstants.SessionIdClaim)?.Value;
    if (!string.IsNullOrWhiteSpace(sid))
    {
        sessionStore.Revoke(sid, reason);
    }
}

/// <summary>Request body for the interactive MFA re-verification endpoint.</summary>
internal sealed record MfaReVerificationRequest
{
    public string Code { get; init; } = string.Empty;
}

/// <summary>Request body for the admin rate-limit unlock endpoint.</summary>
internal sealed record UnlockRequest
{
    public string Type { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

/// <summary>Response body for the session deadlines endpoint.</summary>
internal sealed record SessionDeadlinesResponse(
    DateTimeOffset? AbsoluteDeadline,
    DateTimeOffset? IdleDeadline,
    DateTimeOffset? MfaDeadline,
    DateTimeOffset? EffectiveDeadline,
    bool IsRevoked);

public partial class Program { }
