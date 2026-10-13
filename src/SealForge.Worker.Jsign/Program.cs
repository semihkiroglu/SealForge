using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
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
    public static async Task Main(string[] args)
    {
        if ((args.Length == 1 || args.Length == 2) &&
            string.Equals(args[0], LibPcscReachabilityProbe.ChildArgument, StringComparison.Ordinal))
        {
            Environment.ExitCode = Pkcs11TokenSlotChildProcess.RunPcscReachability(
                args.Length == 2 ? args[1] : null);
            return;
        }

        if (args.Length == 2 &&
            string.Equals(args[0], IsolatedPkcs11TokenSlotChildProcess.ChildArgument, StringComparison.Ordinal))
        {
            Environment.ExitCode = Pkcs11TokenSlotChildProcess.Run(args[1]);
            return;
        }

        if (args.Length == 2 &&
            string.Equals(args[0], IsolatedPkcs11StatusChildProcess.ChildArgument, StringComparison.Ordinal))
        {
            Environment.ExitCode = Pkcs11StatusChildRunner.Run(args[1]);
            return;
        }

        var builder = WebApplication.CreateBuilder(args);

// Provisioned secrets (INTERNAL_API_SECRET) are written by the one-shot
// sealforge-secret-init service into the shared app-secrets volume.
// AddKeyPerFile maps Worker__InternalApiSecret -> Worker:InternalApiSecret;
// env vars still win when both are present (local dev overrides).
builder.Configuration.AddKeyPerFile(
    directoryPath: "/run/sealforge-secrets",
    optional: true,
    reloadOnChange: false);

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
    PcscSocketPath = builder.Configuration["Worker:PcscSocketPath"]
        ?? builder.Configuration["PCSCLITE_CSOCK_NAME"],
    Pkcs11Slot = builder.Configuration["Worker:Pkcs11Slot"],
    Pkcs11ConfigPath = builder.Configuration["Worker:Pkcs11ConfigPath"],
    CertificateLabel = builder.Configuration["Worker:CertificateLabel"],
    CertificateThumbprint = builder.Configuration["Worker:CertificateThumbprint"],
    TimestampUrl = builder.Configuration["Worker:TimestampUrl"]
};
builder.Services.AddSingleton(jsignOptions);
builder.Services.AddSingleton<WorkerTokenConfigurationResolver>();
builder.Services.AddSingleton<JsignCommandBuilder>();

// ── Encrypted PIN store ──────────────────────────────────────
// The private RSA-2048 key is generated inside EncryptedPinStore and remains
// process-local unless token.pin_persist is enabled. Only encrypted AES-GCM
// blobs and, when explicitly enabled, the owner-read-only PKCS#8 key are written
// to the mounted store. The store is the ONLY secret-file lease provider:
// the legacy plaintext token_pin file flow was removed — the browser-encrypted
// blob (Admin Tokens UI) is the single PIN provisioning path.
var encryptedPinStoreOptions = new EncryptedPinStoreOptions
{
    BlobPath = builder.Configuration["Worker:EncryptedPinStorePath"]
        ?? "/var/lib/sealforge/pin/encrypted-pin.blob",
    LeaseDirectory = builder.Configuration["Worker:SecretLeaseDirectory"]
        ?? "/dev/shm/sealforge-leases"
};
builder.Services.AddSingleton(encryptedPinStoreOptions);
builder.Services.AddSingleton<EncryptedPinStore>();
builder.Services.AddSingleton<IEncryptedPinStore>(sp =>
    sp.GetRequiredService<EncryptedPinStore>());
builder.Services.AddSingleton<ISecretFileLeaseProvider>(sp =>
    sp.GetRequiredService<EncryptedPinStore>());

// HttpClient for TSA reachability probe (short timeout, internal only)
builder.Services.AddHttpClient("TimestampProbe", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("SealForge-Worker-HealthProbe/1.0");
});

builder.Services.AddSingleton<HardwareTokenStatusProbe>();
builder.Services.AddSingleton<IPkcs11TokenSlotChildProcess, IsolatedPkcs11TokenSlotChildProcess>();
builder.Services.AddSingleton<IPkcs11StatusChildProcess, IsolatedPkcs11StatusChildProcess>();
builder.Services.AddSingleton<IPcscReachabilityProbe, LibPcscReachabilityProbe>();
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
builder.Services.AddSingleton<TrustBundleStatusProvider>();

// ── Key Access ───────────────────────────────────────────────
builder.Services.AddSingleton<ISwapDetector, ProcSwapsDetector>();
builder.Services.AddSingleton<IKeyAccessProvider, Pkcs11KeyAccessProvider>();
// The processor's startup selector may be empty before Admin -> Tokens saves a
// selection. Pkcs11KeyAccessProvider uses the refreshed runtime-configured
// thumbprint at key-access time and still fails closed without a selection.
var thumbprint = builder.Configuration["Worker:CertificateThumbprint"] ?? string.Empty;
builder.Services.AddSingleton<KeySelector>(sp =>
    new KeySelector.ThumbprintSelector(thumbprint));

// ── Signing & Verification ───────────────────────────────────
builder.Services.AddSingleton<ISigningTool, JsignSigningTool>();
builder.Services.AddSingleton<IVerificationTool, AuthenticodeVerificationTool>();

// ── Hosted Services ───────────────────────────
builder.Services.AddHostedService<Worker>();
builder.Services.AddSingleton<IArtifactRetentionService, ArtifactRetentionService>();
builder.Services.AddHostedService(sp => (ArtifactRetentionService)sp.GetRequiredService<IArtifactRetentionService>());

var app = builder.Build();

// ── Internal API authentication ─────────────────────────────
// The worker status API is bridge-only; every endpoint except /health
// requires the X-Sealforge-Internal shared-secret header.
app.UseMiddleware<InternalApiAuthMiddleware>();

// ── Startup lease sweep ─────────────────────────────────────
// Clean up any stale plaintext lease files left by a previous
// crash or restart before the worker begins processing jobs.
{
var leaseDirectory = builder.Configuration["Worker:SecretLeaseDirectory"]
    ?? "/dev/shm/sealforge-leases";
var materializer = new SecretFileMaterializer(
    leaseDirectory,
    app.Services.GetRequiredService<ILogger<SecretFileMaterializer>>());
await materializer.SweepAsync();
}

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

// Read-only trust bundle summary (CA count, fingerprint, last reload time).
// Admin-only surface: the worker status API is reachable only on the Docker
// internal network and every endpoint except /health requires the shared
// internal secret. The summary is never exposed through public API scopes.
app.MapGet(
    "/api/v1/trust-bundle",
    (TrustBundleStatusProvider provider, CancellationToken cancellationToken) =>
        provider.GetSummaryAsync(cancellationToken))
    .WithName("WorkerTrustBundle");

// Internal-network PIN envelope API. The worker exposes only its public key and
// accepts encrypted material; plaintext PIN values never cross this boundary.
app.MapGet(
    "/api/v1/pin/public-key",
    (HttpResponse response, IEncryptedPinStore store) =>
    {
        response.Headers.CacheControl = "no-store";
        return Results.Ok(store.PublicKey);
    })
    .WithName("WorkerPinPublicKey");

app.MapPut(
    "/api/v1/pin/blob",
    async (EncryptedPinBlob? blob, IEncryptedPinStore store, CancellationToken cancellationToken) =>
    {
        if (blob is null)
        {
            return Results.BadRequest(new PinStoreOperationResponse(
                false,
                "Encrypted PIN blob is required."));
        }

        try
        {
            await store.StoreEncryptedBlobAsync(blob, cancellationToken);
            return Results.Ok(new PinStoreOperationResponse(true));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return Results.BadRequest(new PinStoreOperationResponse(
                false,
                "Encrypted PIN blob could not be authenticated."));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new PinStoreOperationResponse(
                false,
                "Encrypted PIN blob format is invalid."));
        }
        catch (FormatException)
        {
            return Results.BadRequest(new PinStoreOperationResponse(
                false,
                "Encrypted PIN blob format is invalid."));
        }
        catch (InvalidOperationException)
        {
            return Results.BadRequest(new PinStoreOperationResponse(
                false,
                "Encrypted PIN blob is invalid."));
        }
    })
    .WithName("WorkerPinBlob");

app.MapDelete(
    "/api/v1/pin/blob",
    async (IEncryptedPinStore store, CancellationToken cancellationToken) =>
    {
        await store.ZeroizeAsync("token_pin", cancellationToken);
        return Results.Ok(new PinStoreOperationResponse(true));
    })
    .WithName("WorkerPinBlobZeroize");

        await app.RunAsync();
    }
}
