using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Scanners;
using SealForge.Infrastructure.Logging;
using SealForge.Infrastructure.Services;
using SealForge.Infrastructure.Storage;
using SealForge.Worker.Jsign;

// SealForge Worker — no public HTTP port (pure background service).
// This is a pure BackgroundService worker that processes signing jobs
// from the PostgreSQL queue using Jsign for signing and supported external
// tools for verification.

var builder = Host.CreateApplicationBuilder(args);

// Keep background-service stdout in the same structured JSON format as Web.
builder.Logging.AddSealForgeJsonConsole();

// ── Persistence ──────────────────────────────────────────────
var connectionString = builder.Configuration.GetConnectionString("SealForgeDb");
if (!string.IsNullOrEmpty(connectionString))
{
    builder.Services.AddDbContext<SealForgeDbContext>(options =>
        options.UseNpgsql(connectionString));
}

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
var jsignOptions = new JsignOptions
{
    ExecutablePath = builder.Configuration["Worker:JsignExecutablePath"] ?? "/usr/local/bin/jsign",
    Pkcs11ModulePath = builder.Configuration["Worker:Pkcs11ModulePath"],
    CertificateThumbprint = builder.Configuration["Worker:CertificateThumbprint"],
    PinSecretFilePath = builder.Configuration["Worker:PinSecretFilePath"],
    TimestampUrl = builder.Configuration["Worker:TimestampUrl"]
};
builder.Services.AddSingleton(jsignOptions);
builder.Services.AddSingleton<JsignCommandBuilder>();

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
// Register the key selector from configured thumbprint (required — fail closed if missing)
var thumbprint = builder.Configuration["Worker:CertificateThumbprint"]
    ?? throw new InvalidOperationException(
        "Worker:CertificateThumbprint configuration is required but was not provided. "
        + "Set this to the certificate thumbprint used for signing.");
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

var host = builder.Build();
host.Run();
