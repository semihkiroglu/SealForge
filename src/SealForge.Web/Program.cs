using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using MudBlazor.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Application.Policies;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Infrastructure.Logging;
using SealForge.Infrastructure.Services;
using SealForge.Infrastructure.Storage;
using SealForge.Web.Auth;
using SealForge.Web.Components;
using SealForge.Web.Middleware;
using SealForge.Web.Services;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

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
builder.Services.AddDbContext<SealForgeDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("SealForgeDb") ??
        "Host=localhost;Database=sealforge;Username=postgres;Password=postgres"));

builder.Services.AddScoped<IAuditService, DefaultAuditService>();
builder.Services.AddScoped<DownloadGate>();
builder.Services.AddScoped<SigningJobQueueService>();
builder.Services.AddScoped<IHealthWarningService, HealthWarningService>();

// Singleton: TLS certificate metadata caching from trusted proxy headers
builder.Services.AddSingleton<ITlsCertificateMetadataService, TlsCertificateMetadataService>();

// Retention: periodic cleanup of expired artifacts
builder.Services.AddSingleton<IArtifactRetentionService, ArtifactRetentionService>();
builder.Services.AddHostedService(sp => (ArtifactRetentionService)sp.GetRequiredService<IArtifactRetentionService>());

// ── Security Services ────────────────────────────────────────────
builder.Services.AddScoped<IApiKeyHasher, ApiKeyHasher>();
builder.Services.AddScoped<IApiKeyCredentialService, ApiKeyCredentialService>();
builder.Services.AddScoped<IApiClientAccessPolicy, ApiClientAccessPolicy>();
builder.Services.AddSingleton<IApiClientRateLimiter>(_ =>
    new InMemoryApiClientRateLimiter(maxRequests: 100, windowSeconds: 60));
builder.Services.AddScoped<IInteractiveMfaPolicy, InteractiveMfaPolicy>();
builder.Services.AddScoped<InteractiveLoginService>();
builder.Services.AddScoped<AdminPasswordResetService>();
builder.Services.AddScoped<InteractiveMfaFreshnessService>();
builder.Services.AddScoped<SecurityStampValidator>();
builder.Services.AddSingleton<InitialSetupService>();

// Register secret protector for encrypted storage (TOTP secrets, LDAP bind secrets, etc.)
// In production, provide key file path via configuration.
var secretProtectorKeyPath = builder.Configuration.GetValue<string>("SecretProtector:KeyFilePath")
    ?? "/run/secrets/sealforge_protector_key";
builder.Services.AddSingleton<ISecretProtector>(sp =>
    new FileBasedSecretProtector(secretProtectorKeyPath, sp.GetService<ILogger<FileBasedSecretProtector>>()));

// Register the admin action auth service BEFORE auth middleware so it's available
builder.Services.AddScoped<IAdminActionAuthorizationService, DefaultAdminActionAuthorizationService>();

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
        options.ExpireTimeSpan = AuthConstants.SessionAbsoluteLifetime;
        options.SlidingExpiration = false;
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/access-denied";

        // Enforce idle timeout and absolute lifetime via cookie claims,
        // and validate user security stamp for session revocation.
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var now = DateTimeOffset.UtcNow;
                var principal = context.Principal;

                if (principal == null)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Check session creation time for absolute lifetime
                var sessionCreatedAtStr = principal.FindFirst(AuthConstants.SessionCreatedAtClaim)?.Value;
                if (string.IsNullOrWhiteSpace(sessionCreatedAtStr) ||
                    !DateTimeOffset.TryParse(sessionCreatedAtStr, out var sessionCreatedAt))
                {
                    context.RejectPrincipal();
                    return;
                }

                if (now - sessionCreatedAt > AuthConstants.SessionAbsoluteLifetime)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Check last activity time for idle timeout
                var lastActivityAtStr = principal.FindFirst(AuthConstants.LastActivityAtClaim)?.Value;
                if (string.IsNullOrWhiteSpace(lastActivityAtStr) ||
                    !DateTimeOffset.TryParse(lastActivityAtStr, out var lastActivityAt))
                {
                    context.RejectPrincipal();
                    return;
                }

                if (now - lastActivityAt > AuthConstants.SessionIdleTimeout)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Validate user security stamp against DB — reject if user missing,
                // disabled, or stamp has been rotated (session revoked).
                var validator = context.HttpContext.RequestServices
                    .GetRequiredService<SecurityStampValidator>();
                var stampResult = await validator.ValidateAsync(principal);
                if (!stampResult.IsValid)
                {
                    context.RejectPrincipal();
                    return;
                }

                // Update last activity timestamp and renew the cookie
                // (claims mutation requires re-issuing the ticket)
                var identity = principal.Identity as ClaimsIdentity;
                if (identity != null)
                {
                    // Remove old last_activity_at
                    var oldClaim = identity.FindFirst(AuthConstants.LastActivityAtClaim);
                    if (oldClaim != null)
                    {
                        identity.RemoveClaim(oldClaim);
                    }
                    identity.AddClaim(new Claim(AuthConstants.LastActivityAtClaim, now.ToString("O")));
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
    new LocalArtifactStorage(Path.Combine(Directory.GetCurrentDirectory(), "artifacts")));

// HttpContext accessor for login pages
builder.Services.AddHttpContextAccessor();

// DataProtection key persistence (avoid ephemeral key warning on every restart)
builder.Services.AddDataProtection()
    .SetApplicationName("SealForge")
    .PersistKeysToFileSystem(new DirectoryInfo("/var/lib/sealforge/dataprotection-keys"));

var app = builder.Build();

// Establish the correlation scope before any request-processing middleware.
app.UseMiddleware<CorrelationIdMiddleware>();

// ── TLS Metadata Middleware ───────────────────────────────────
// Reads X-SealForge-Tls-* headers from trusted reverse proxy
// requests and caches certificate metadata for health display
// and fingerprint change detection.
// MUST RUN BEFORE forwarded headers middleware so that
// HttpContext.Connection.RemoteIpAddress still holds the direct
// Nginx / reverse-proxy peer IP, not the external client IP
// that UseForwardedHeaders will inject from X-Forwarded-For.
// Trusted-header validation (IsTrustedRemoteIp) relies on the
// real peer address, not the forwarded client IP.
app.UseMiddleware<TlsMetadataMiddleware>();

// ── Forwarded Headers (HTTPS termination behind Nginx) ──────────
// Trust X-Forwarded-For and X-Forwarded-Proto so redirects and
// auth challenge URLs use the correct scheme when TLS is terminated
// by a reverse proxy. Only private/internal IP networks and loopback
// are trusted to supply forwarded headers.
// Must run after TlsMetadataMiddleware (which needs the raw peer IP)
// and before UseHttpsRedirection.
// See: https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
    ForwardLimit = 2
};
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownIPNetworks.Add(new System.Net.IPNetwork(
    IPAddress.Parse("10.0.0.0"), 8));
forwardedHeadersOptions.KnownIPNetworks.Add(new System.Net.IPNetwork(
    IPAddress.Parse("172.16.0.0"), 12));
forwardedHeadersOptions.KnownIPNetworks.Add(new System.Net.IPNetwork(
    IPAddress.Parse("192.168.0.0"), 16));
forwardedHeadersOptions.KnownIPNetworks.Add(new System.Net.IPNetwork(
    IPAddress.Parse("127.0.0.0"), 8));
forwardedHeadersOptions.KnownProxies.Clear();
forwardedHeadersOptions.KnownProxies.Add(IPAddress.Loopback);
forwardedHeadersOptions.KnownProxies.Add(IPAddress.IPv6Loopback);
app.UseForwardedHeaders(forwardedHeadersOptions);

// ── Auto-migrate database on startup ────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
    try
    {
        db.Database.Migrate();
        app.Logger.LogInformation("Database migrations applied successfully");
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Database migration failed — app may start with incomplete schema");
    }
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

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAntiforgery();

// ── Authentication & Authorization Middleware ────────────────────
app.UseAuthentication();
app.UseAuthorization();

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

static string ResolveSourceIp(HttpContext context)
{
    var forwardedFor = context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
    if (!string.IsNullOrWhiteSpace(forwardedFor))
        return forwardedFor.Split(',')[0].Trim();

    return context.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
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
            request.Query["limit"].ToString(),
            request.Query["offset"].ToString(),
            out var exportQuery,
            out var validationError))
    {
        return Results.BadRequest(new { error = validationError });
    }

    var validatedQuery = exportQuery!;
    var auditEvents = await validatedQuery
        .ApplyTo(db.AuditEvents.AsNoTracking())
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

var v1Api = app.MapGroup("/api/v1")
    .RequireAuthorization(AuthConstants.ApiClientPolicy);

// POST /api/v1/signing-jobs — submit a new signing job via multipart form
v1Api.MapPost("/signing-jobs", async (
    HttpRequest request,
    HttpContext httpContext,
    IAuditService auditService,
    SealForgeDbContext db,
    IArtifactStorage storage,
    IArtifactTypeDetector detector,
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

    var job = new SigningJob(
        Guid.NewGuid().ToString("N"),
        file.FileName,
        artifactType,
        clientCorrelationId);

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
    if (job == null)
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
        job.FailureReason);

    await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.JobStatus, AuditOutcomes.Success, 200,
        jobId: job.Id,
        clientCorrelationId: job.ClientCorrelationId,
        metadata: new Dictionary<string, object?> { ["status"] = job.Status.ToString() }, cancellationToken: ct);

    return Results.Ok(response);
})
.WithName("GetSigningJobStatus");

// GET /api/v1/signing-jobs/{jobId}/download — download signed artifact
v1Api.MapGet("/signing-jobs/{jobId:guid}/download", async (
    Guid jobId,
    HttpContext httpContext,
    IAuditService auditService,
    SealForgeDbContext db,
    DownloadGate downloadGate,
    IArtifactStorage storage,
    CancellationToken ct) =>
{
    var job = await db.SigningJobs.FindAsync(new object[] { jobId }, ct);
    if (job == null)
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

    // Track download — sets short post-download TTL for artifact cleanup
    job.MarkDownloaded(TimeSpan.FromMinutes(30));
    await db.SaveChangesAsync(ct);

    await RecordApiAccessAsync(auditService, httpContext, AuditEventTypes.ArtifactDownload, AuditOutcomes.Success, 200,
        jobId: job.Id,
        clientCorrelationId: job.ClientCorrelationId,
        metadata: new Dictionary<string, object?> { ["fileName"] = job.FileName }, cancellationToken: ct);

    return Results.File(stream, "application/octet-stream", job.FileName);
})
.WithName("DownloadSignedArtifact");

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

public partial class Program { }
