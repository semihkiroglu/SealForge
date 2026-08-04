using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Scanners;
using SealForge.Infrastructure.Logging;
using SealForge.Infrastructure.Services;
using SealForge.Infrastructure.Storage;
using SealForge.Worker.Jsign;

// SealForge Worker — background signing service with an internal status API.
// The status API is exposed only on the Docker network; it is not published
// through a host port or the reverse proxy.

internal static class WorkerProgram
{
    public static void Main(string[] args)
    {
        if (args.Length == 2 &&
            string.Equals(args[0], IsolatedPkcs11TokenSlotChildProcess.ChildArgument, StringComparison.Ordinal))
        {
            Environment.ExitCode = Pkcs11TokenSlotChildProcess.Run(args[1]);
            return;
        }

        var builder = WebApplication.CreateBuilder(args);

var statusApiPort = builder.Configuration.GetValue("Worker:StatusApiPort", 8081);
builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(statusApiPort));

// Keep background-service stdout in the same structured JSON format as Web.
builder.Logging.AddSealForgeJsonConsole();

// ── Persistence ──────────────────────────────────────────────
var connectionString = builder.Configuration.GetConnectionString("SealForgeDb");
if (!string.IsNullOrEmpty(connectionString))
{
    builder.Services.AddDbContext<SealForgeDbContext>(options =>
        options.UseNpgsql(connectionString));
}
builder.Services.AddSingleton<IRuntimeConfigurationService, RuntimeConfigurationService>();

// ── Queue ────────────────────────────────────────────────────
builder.Services.AddTransient<SigningJobQueueService>();
builder.Services.AddScoped<IAuditService, DefaultAuditService>();

// ── Processor ────────────────────────────────────────────────
builder.Services.AddTransient<SigningJobProcessor>();

// ── Scanners ─────────────────────────────────────────────────
builder.Services.AddSingleton<IArtifactScanner, NoOpScanner>();

// ── Storage ──────────────────────────────────────────────────
var artifactStoragePath = builder.Configuration["Worker:ArtifactStoragePath"]
    ?? "/var/lib/sealforge/artifacts";
builder.Services.AddSingleton<IArtifactStorage>(
    _ => new LocalArtifactStorage(artifactStoragePath));

// ── Jsign Configuration ─────────────────────────────────────
// Jsign is bundled in the worker image at a pinned path
// (see deploy/docker/worker/Dockerfile, JSIGN_VERSION + JSIGN_SHA256).
// The executable path is intentionally NOT a configuration source.
var jsignOptions = new JsignOptions
{
    ExecutablePath = "/usr/local/bin/jsign",
    Pkcs11ModulePath = builder.Configuration["Worker:Pkcs11ModulePath"],
    Pkcs11ExtraLibs = builder.Configuration["PKCS11_EXTRA_LIBS"]
        ?? builder.Configuration["Worker:Pkcs11ExtraLibs"],
    Pkcs11Slot = builder.Configuration["Worker:Pkcs11Slot"],
    Pkcs11ConfigPath = builder.Configuration["Worker:Pkcs11ConfigPath"],
    CertificateLabel = builder.Configuration["Worker:CertificateLabel"],
    CertificateThumbprint = builder.Configuration["Worker:CertificateThumbprint"],
    PinSecretFilePath = builder.Configuration["Worker:PinSecretFilePath"],
    TimestampUrl = builder.Configuration["Worker:TimestampUrl"]
};
builder.Services.AddSingleton(jsignOptions);
builder.Services.AddSingleton<JsignCommandBuilder>();

// HttpClient for TSA reachability probe (short timeout, internal only)
builder.Services.AddHttpClient("TimestampProbe", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("SealForge-Worker-HealthProbe/1.0");
});

builder.Services.AddSingleton<HardwareTokenStatusProbe>();
builder.Services.AddSingleton<IPkcs11TokenSlotChildProcess, IsolatedPkcs11TokenSlotChildProcess>();
builder.Services.AddSingleton<Pkcs11TokenSlotScanner>();

var verificationOptions = new AuthenticodeVerificationOptions
{
    OsslsigncodeExecutablePath = builder.Configuration["Worker:OsslsigncodeExecutablePath"]
        ?? "/usr/bin/osslsigncode",
    DotnetExecutablePath = builder.Configuration["Worker:DotnetExecutablePath"]
        ?? "/usr/bin/dotnet",
    TrustedCertificateBundlePath = builder.Configuration["Worker:VerificationTrustStorePath"]
        ?? "/etc/ssl/certs/ca-certificates.crt"
};
builder.Services.AddSingleton(verificationOptions);

// ── Key Access ───────────────────────────────────────────────
builder.Services.AddSingleton<IKeyAccessProvider, Pkcs11KeyAccessProvider>();
// Register the key selector from the configured thumbprint. An empty value is
// intentionally allowed so the status API can report an unconfigured worker;
// Pkcs11KeyAccessProvider still fails closed for signing in that case.
var thumbprint = builder.Configuration["Worker:CertificateThumbprint"] ?? string.Empty;
builder.Services.AddSingleton<KeySelector>(sp =>
    new KeySelector.ThumbprintSelector(thumbprint));

// ── Signing & Verification ───────────────────────────────────
builder.Services.AddSingleton<ISigningTool, JsignSigningTool>();
builder.Services.AddSingleton<IVerificationTool, AuthenticodeVerificationTool>();

// ── Secrets ──────────────────────────────────────────────────
var secretsDirectory = builder.Configuration["Worker:SecretsDirectory"]
    ?? "/run/secrets";
builder.Services.AddSingleton<ISecretProvider>(
    _ => new PlainFileSecretProvider(secretsDirectory));

// ── Hosted Services ───────────────────────────
builder.Services.AddHostedService<Worker>();
builder.Services.AddSingleton<IArtifactRetentionService, ArtifactRetentionService>();
builder.Services.AddHostedService(sp => (ArtifactRetentionService)sp.GetRequiredService<IArtifactRetentionService>());

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new
{
    status = "Healthy",
    service = "SealForge Worker"
})).WithName("WorkerHealth");

app.MapGet(
    "/api/v1/token-status",
    (HardwareTokenStatusProbe probe, CancellationToken cancellationToken) =>
        probe.GetStatusAsync(cancellationToken))
    .WithName("WorkerTokenStatus");

app.MapGet(
    "/api/v1/token-slots",
    (Pkcs11TokenSlotScanner scanner, CancellationToken cancellationToken) =>
        scanner.ScanAsync(cancellationToken))
    .WithName("WorkerTokenSlots");

        app.Run();
    }
}
