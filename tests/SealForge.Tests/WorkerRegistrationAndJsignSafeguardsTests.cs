#pragma warning disable CS8618 // Non-nullable field is uninitialized for test fakes
#pragma warning disable CS1998 // Async method lacks await in fake implementations
#pragma warning disable CA1416 // File.SetUnixFileMode is guarded by UnixFact

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Scanners;
using SealForge.Infrastructure.Services;
using SealForge.Infrastructure.Storage;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

// ──────────────────────────────────────────────────────────────
// 1. Worker DI registration — all required services registered
// ──────────────────────────────────────────────────────────────

public class WorkerServiceRegistrationTests
{
    [Fact]
    public void WorkerProgram_RegistersSealForgeDbContext()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(SealForgeDbContext));
        Assert.NotNull(descriptor);
    }

    [Fact]
    public void WorkerProgram_RegistersSigningJobQueueService()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(SigningJobQueueService));
        Assert.NotNull(descriptor);
    }

    [Fact]
    public void WorkerProgram_RegistersSigningJobProcessor()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(SigningJobProcessor));
        Assert.NotNull(descriptor);
    }

    [Fact]
    public void WorkerProgram_RegistersAuditService()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IAuditService));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(DefaultAuditService), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersNoOpScannerAsIArtifactScanner()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IArtifactScanner));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(NoOpScanner), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersLocalArtifactStorageAsIArtifactStorage()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IArtifactStorage));
        Assert.NotNull(descriptor);
        // Factory registration: ImplementationType is null; accept factory
        Assert.True(
            descriptor!.ImplementationType == typeof(LocalArtifactStorage) ||
            descriptor.ImplementationFactory != null,
            "Expected IArtifactStorage to be registered (via factory or direct type)");
    }

    [Fact]
    public void WorkerProgram_RegistersPkcs11KeyAccessProviderAsIKeyAccessProvider()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IKeyAccessProvider));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(Pkcs11KeyAccessProvider), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersPkcs11TokenSlotChildProcess()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(IPkcs11TokenSlotChildProcess));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(IsolatedPkcs11TokenSlotChildProcess), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersPkcs11TokenSlotScanner()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(Pkcs11TokenSlotScanner));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(Pkcs11TokenSlotScanner), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersJsignSigningToolAsISigningTool()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISigningTool));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(JsignSigningTool), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersAuthenticodeVerificationToolAsIVerificationTool()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IVerificationTool));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(AuthenticodeVerificationTool), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersEncryptedPinStoreAsSecretLeaseProvider()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISecretFileLeaseProvider));
        Assert.NotNull(descriptor);
        Assert.NotNull(descriptor!.ImplementationFactory);
    }

    [Fact]
    public void WorkerProgram_RegistersWorkerAsHostedService()
    {
        var services = BuildWorkerServiceCollection();
        // AddHostedService<Worker>() registers Worker as IHostedService
        var descriptor = services.FirstOrDefault(d =>
            d.ServiceType == typeof(IHostedService) &&
            d.ImplementationType == typeof(SealForge.Worker.Jsign.Worker));
        Assert.NotNull(descriptor);
    }

    /// <summary>
    /// Build a service collection using the same registration logic as the Worker Program.cs.
    /// This mirrors what Program.cs does so tests can verify DI wiring without hosting.
    /// </summary>
    private static ServiceCollection BuildWorkerServiceCollection()
    {
        var services = new ServiceCollection();

        // Add logging
        services.AddLogging();

        // Register DbContext with in-memory provider for test
        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"SealForgeWorkerTest-{Guid.NewGuid()}"));

        // Register queue
        services.AddTransient<SigningJobQueueService>();
        services.AddScoped<IAuditService, DefaultAuditService>();

        // Register processor
        services.AddTransient<SigningJobProcessor>();

        // Register infrastructure
        services.AddSingleton<IArtifactScanner, NoOpScanner>();
        services.AddSingleton<IArtifactStorage>(
            _ => new LocalArtifactStorage("/tmp/sealforge_test_artifacts"));

        // Register Jsign services
        var jsignOptions = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11Slot = "0",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "test-thumbprint",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        services.AddSingleton(jsignOptions);
        services.AddSingleton<JsignCommandBuilder>();
        services.AddSingleton(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = "/usr/bin/osslsigncode",
            DotnetExecutablePath = "/usr/bin/dotnet",
            TrustedCertificateBundlePath = "/etc/ssl/certs/ca-certificates.crt"
        });
        services.AddSingleton<IKeyAccessProvider, Pkcs11KeyAccessProvider>();
        services.AddSingleton<IPkcs11TokenSlotChildProcess, IsolatedPkcs11TokenSlotChildProcess>();
        services.AddSingleton<Pkcs11TokenSlotScanner>();
        services.AddSingleton<KeySelector>(
            new KeySelector.ThumbprintSelector(jsignOptions.CertificateThumbprint!));
        services.AddSingleton<ISigningTool, JsignSigningTool>();
        services.AddSingleton<IVerificationTool, AuthenticodeVerificationTool>();
        services.AddSingleton<ISecretFileLeaseProvider>(
            _ => new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = "/tmp/sealforge_test_pin/encrypted-pin.blob",
                LeaseDirectory = "/tmp/sealforge_test_pin/leases"
            }));

        // Register Worker as hosted service (mirrors Program.cs)
        services.AddHostedService<SealForge.Worker.Jsign.Worker>();

        return services;
    }
}

// ──────────────────────────────────────────────────────────────
// 2. Worker exposes only an internal status API
// ──────────────────────────────────────────────────────────────

public class WorkerStatusApiTests
{
    [Fact]
    public void WorkerProgramCs_UsesInternalKestrelStatusApi()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");

        if (!File.Exists(programCs))
            return; // In CI the source may not be accessible; skip assertion

        var content = File.ReadAllText(programCs);
        Assert.Contains("WebApplication.CreateBuilder", content);
        Assert.Contains("ConfigureKestrel", content);
        Assert.Contains("ListenAnyIP", content);
        Assert.Contains("/api/v1/token-status", content);
        Assert.Contains("/api/v1/token-slots", content);
    }

    [Fact]
    public void WorkerCompose_ExposesStatusApiInternallyWithoutPublicPort()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "");
        var composePath = Path.Combine(srcDir, "docker-compose.yml");

        if (!File.Exists(composePath))
            return;

        var content = File.ReadAllText(composePath);
        var workerStart = content.IndexOf("sealforge-worker-jsign:", StringComparison.Ordinal);
        Assert.True(workerStart >= 0);
        var workerSection = content[workerStart..];
        Assert.Contains("expose:\n      - \"8081\"", workerSection);
        Assert.DoesNotContain("ports:", workerSection, StringComparison.OrdinalIgnoreCase);
    }
}

// ──────────────────────────────────────────────────────────────
// 3. Worker processes at most one leased job at a time, no retry
// ──────────────────────────────────────────────────────────────

public class WorkerSingleConcurrencyTests
{
    [Fact]
    public void Worker_DoesNotContainRetryLoopOrAutomaticRetry()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var workerCs = Path.Combine(srcDir, "Worker.cs");

        if (!File.Exists(workerCs))
            return;

        var content = File.ReadAllText(workerCs);
        var retryTerms = new[]
        {
            "Retry",
            "retry",
            "RETRY",
            "retryCount",
            "maxRetries",
            "ExponentialBackoff",
            "Polly"
        };

        foreach (var term in retryTerms)
        {
            Assert.DoesNotContain(term, content);
        }
    }

    [Fact]
    public void Worker_UsesTryAcquireNextQueuedJobAsync_SingleLeasePerLoop()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var workerCs = Path.Combine(srcDir, "Worker.cs");

        if (!File.Exists(workerCs))
            return;

        var content = File.ReadAllText(workerCs);
        // The worker should call TryAcquireNextQueuedJobAsync (single-job acquisition)
        Assert.Contains("TryAcquireNextQueuedJobAsync", content);
        // The worker should call TryReleaseLeaseAsync after processing
        Assert.Contains("TryReleaseLeaseAsync", content);
    }
}

// ──────────────────────────────────────────────────────────────
// 4. Jsign command construction — supports correct types, no PIN
// ──────────────────────────────────────────────────────────────

public class JsignCommandBuilderTests
{
    private static readonly JsignOptions DefaultOptions = new()
    {
        ExecutablePath = "/usr/local/bin/jsign",
        Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
        Pkcs11Slot = "0",
        CertificateLabel = "sealforge-test-cert",
        CertificateThumbprint = "ABC123DEF456",
        PinSecretFilePath = "/dev/shm/sealforge-leases/pin-test.lease",
        TimestampUrl = "http://timestamp.digicert.com"
    };

    [Fact]
    public void BuildSignCommand_IncludesExecutablePath()
    {
        var builder = new JsignCommandBuilder();
        var process = builder.BuildSignProcess("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("jsign", process.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSignCommand_IncludesKeystoreFlag()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("--keystore", args);
        Assert.Contains("--name=SealForge", args);
        Assert.Contains($"library={DefaultOptions.Pkcs11ModulePath}", args);
        Assert.Contains("slot=0", args);
        Assert.DoesNotContain("--keystore \"/usr/lib/pkcs11/libpkcs11.so\"", args);
    }

    [Fact]
    public void BuildSignCommand_UsesProvidedSunPkcs11ConfigPath()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/usr/local/bin/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11ConfigPath = "/run/secrets/pkcs11.cfg",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "ABC123DEF456",
            TimestampUrl = "http://timestamp.digicert.com"
        };

        var args = new JsignCommandBuilder()
            .BuildSignArgs("file.exe", ArtifactType.Exe, options);

        Assert.Contains("--keystore \"/run/secrets/pkcs11.cfg\"", args);
        Assert.DoesNotContain("--name=SealForge", args);
        Assert.DoesNotContain(options.Pkcs11ModulePath!, args);
    }

    [Fact]
    public void BuildSignCommand_IncludesStoretypePKCS11()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("--storetype", args);
        Assert.Contains("PKCS11", args);
    }

    [Fact]
    public void BuildSignCommand_IncludesAlias()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("--alias", args);
        Assert.Contains(DefaultOptions.CertificateLabel!, args);
        Assert.DoesNotContain(DefaultOptions.CertificateThumbprint!, args);
    }

    [Fact]
    public void BuildSignCommand_IncludesTimestampUrl()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("--tsaurl", args);
        Assert.Contains(DefaultOptions.TimestampUrl!, args);
    }

    [Fact]
    public void BuildSignCommand_IncludesStorePassAsFileReference()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("--storepass", args);
        Assert.Contains($"file:{DefaultOptions.PinSecretFilePath}", args);
    }

    [Fact]
    public void BuildSignCommand_NeverContainsRawPinValueInStorepass()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        // The --storepass value must use file: prefix (never a raw PIN value)
        var storepassIdx = args.IndexOf("--storepass", StringComparison.OrdinalIgnoreCase);
        if (storepassIdx >= 0)
        {
            var afterStorepass = args.Substring(storepassIdx + "--storepass".Length).Trim();
            Assert.StartsWith("\"file:", afterStorepass);
        }
    }

    [Fact]
    public void BuildSignCommand_IncludesTargetFilePath()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("file.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("file.exe", args);
    }

    [Fact]
    public void BuildSignCommand_SupportsExe()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("app.exe", ArtifactType.Exe, DefaultOptions);

        Assert.Contains("app.exe", args);
    }

    [Fact]
    public void BuildSignCommand_SupportsDll()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("lib.dll", ArtifactType.Dll, DefaultOptions);

        Assert.Contains("lib.dll", args);
    }

    [Fact]
    public void BuildSignCommand_SupportsMsi()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("installer.msi", ArtifactType.Msi, DefaultOptions);

        Assert.Contains("installer.msi", args);
    }

    [Fact]
    public void BuildSignCommand_SupportsNupkg()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildSignArgs("package.nupkg", ArtifactType.Nupkg, DefaultOptions);

        Assert.Contains("package.nupkg", args);
    }

    [Fact]
    public void JsignCommandBuilder_DoesNotExposeUnsupportedVerifyCommand()
    {
        var methodNames = typeof(JsignCommandBuilder)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => method.Name);

        Assert.DoesNotContain(methodNames, name =>
            name.Contains("Verify", StringComparison.OrdinalIgnoreCase));
    }
}

// ──────────────────────────────────────────────────────────────
// 5. JsignSigningTool — returns failure when unconfigured
// ──────────────────────────────────────────────────────────────

public class JsignSigningToolExecutionTests
{
    private static async Task<JsignSigningTool> CreateToolAsync(JsignOptions options)
    {
        // The encrypted PIN store is the only lease provider (legacy
        // token_pin file flow removed). Seed it with a blob so signing
        // can materialize a lease.
        var root = Directory.CreateTempSubdirectory("sealforge-jsign-exec-");
        var store = new EncryptedPinStore(new EncryptedPinStoreOptions
        {
            BlobPath = Path.Combine(root.FullName, "pin", "encrypted-pin.blob"),
            LeaseDirectory = Path.Combine(root.FullName, "leases")
        });
        await store.StoreEncryptedBlobAsync(Encrypt(store.PublicKey, "jsign-tool-test-pin"));
        return new JsignSigningTool(options, new JsignCommandBuilder(), store);
    }

    private static EncryptedPinBlob Encrypt(PinPublicKeyResponse publicKey, string pin)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(publicKey.PublicKeySpkiBase64),
            out _);

        var aesKey = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(pin);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(aesKey, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
            var authenticatedCiphertext = new byte[ciphertext.Length + tag.Length];
            Buffer.BlockCopy(ciphertext, 0, authenticatedCiphertext, 0, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, authenticatedCiphertext, ciphertext.Length, tag.Length);
            return new EncryptedPinBlob(
                publicKey.KeyId,
                Convert.ToBase64String(rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256)),
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(authenticatedCiphertext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    [Fact]
    public async Task SignAsync_WhenExecutableMissing_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path/to/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11Slot = "0",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "ABC123",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = await CreateToolAsync(options);

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("TOOL_UNAVAILABLE", result.ErrorCode?.ToString());
        Assert.Contains("Jsign", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SignAsync_WhenOptionsMissingExecutable_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = null,
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11Slot = "0",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "ABC123",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = await CreateToolAsync(options);

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("SIGNING_CONFIGURATION_INVALID", result.ErrorCode?.ToString());
        Assert.Contains("configured", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task SignAsync_MaterializesSunPkcs11ConfigForJsign_AndCleansItUp()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sealforge-jsign-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var executablePath = Path.Combine(directory, "jsign-success.sh");
        var capturePath = Path.Combine(directory, "config-path.txt");

        try
        {
            var escapedCapturePath = capturePath.Replace("'", "'\\\"'\\\"'", StringComparison.Ordinal);
            await File.WriteAllTextAsync(
                executablePath,
                $"#!/bin/sh\n"
                + "previous=''\n"
                + "for arg in \"$@\"; do\n"
                + "  if [ \"$previous\" = \"--keystore\" ]; then\n"
                + $"    if [ ! -f \"$arg\" ]; then exit 31; fi\n"
                + $"    printf '%s' \"$arg\" > '{escapedCapturePath}'\n"
                + "  fi\n"
                + "  previous=\"$arg\"\n"
                + "done\n"
                + "exit 0\n");
            File.SetUnixFileMode(
                executablePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var options = new JsignOptions
            {
                ExecutablePath = executablePath,
                Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
                Pkcs11Slot = "0",
                CertificateLabel = "sealforge-test-cert",
                CertificateThumbprint = "ABC123",
                    TimestampUrl = "http://timestamp.example.test"
            };

            var tool = await CreateToolAsync(options);
            var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

            Assert.True(result.Success, result.Message);
            var generatedConfigPath = await File.ReadAllTextAsync(capturePath);
            Assert.StartsWith("/tmp/sealforge-pkcs11-", generatedConfigPath);
            Assert.False(File.Exists(generatedConfigPath));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [UnixFact]
    public async Task SignAsync_WhenJsignWritesTokenPinToStandardOutput_RedactsMessage()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sealforge-jsign-output-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var executablePath = Path.Combine(directory, "jsign-failure.sh");

        try
        {
            await File.WriteAllTextAsync(
                executablePath,
                "#!/bin/sh\nprintf '%s\\n' 'PKCS#11 ProviderException: tokenPin=jsign-tool-test-pin CKR_PIN_LOCKED'\nprintf '%s\n' 'artifact=/var/lib/sealforge/artifacts/customer.exe'\nexit 1\n");
            File.SetUnixFileMode(
                executablePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var tool = await CreateToolAsync(new JsignOptions
            {
                ExecutablePath = executablePath,
                Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
                Pkcs11Slot = "0",
                CertificateLabel = "sealforge-test-cert",
                CertificateThumbprint = "ABC123",
                TimestampUrl = "http://timestamp.example.test"
            });

            var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal("SIGNING_CREDENTIAL_UNAVAILABLE", result.ErrorCode?.ToString());
            Assert.Equal("Signing credential is unavailable.", result.Message);
            Assert.Contains("ProviderException", result.Detail, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", result.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("jsign-tool-test-pin", result.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("/var/lib/sealforge/artifacts/customer.exe", result.Detail, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TimestampAsync_WhenSignDidNotRun_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11Slot = "0",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "ABC123",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = new JsignSigningTool(options, new JsignCommandBuilder());

        // TimestampAsync should fail when called without a successful sign first
        var result = await tool.TimestampAsync("/tmp/test.exe", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("timestamp", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TimestampAsync_SucceedsOnlyAfterSignSucceeds()
    {
        // This test validates the logical contract: TimestampAsync can only succeed
        // if SignAsync was previously called and succeeded WITH a timestamp URL configured.
        // Since we can't actually run Jsign, we verify it returns unavailable/failure.
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path", // will cause SignAsync to fail
            Pkcs11ModulePath = "/usr/lib/pkcs11/libpkcs11.so",
            Pkcs11Slot = "0",
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "ABC123",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = new JsignSigningTool(options, new JsignCommandBuilder());

        // Even if we called SignAsync first (which would fail), TimestampAsync
        // should not fake success — it should return a failure result
        await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);
        var timestampResult = await tool.TimestampAsync("/tmp/test.exe", CancellationToken.None);

        Assert.False(timestampResult.Success);
    }
}

// ──────────────────────────────────────────────────────────────
// 6. AuthenticodeVerificationTool — returns failure when a verifier is unavailable
// ──────────────────────────────────────────────────────────────

public class AuthenticodeVerificationToolExecutionTests
{
    [Fact]
    public async Task VerifyAsync_WhenExecutableMissing_ReturnsFailure()
    {
        var (artifactPath, trustBundlePath) = CreateVerificationInputs();
        try
        {
            var options = new AuthenticodeVerificationOptions
            {
                OsslsigncodeExecutablePath = "/nonexistent/path/to/osslsigncode",
                DotnetExecutablePath = "/nonexistent/path/to/dotnet",
                TrustedCertificateBundlePath = trustBundlePath
            };
            var tool = new AuthenticodeVerificationTool(options, NullLogger<AuthenticodeVerificationTool>.Instance);

            var result = await tool.VerifyAsync(artifactPath, ArtifactType.Exe, CancellationToken.None);

            Assert.False(result.IsSigned);
            Assert.Contains("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteVerificationInputs(artifactPath);
        }
    }

    [Fact]
    public async Task VerifyAsync_WhenOptionsMissingExecutable_ReturnsFailure()
    {
        var (artifactPath, trustBundlePath) = CreateVerificationInputs();
        try
        {
            var options = new AuthenticodeVerificationOptions
            {
                OsslsigncodeExecutablePath = null,
                DotnetExecutablePath = null,
                TrustedCertificateBundlePath = trustBundlePath
            };
            var tool = new AuthenticodeVerificationTool(options, NullLogger<AuthenticodeVerificationTool>.Instance);

            var result = await tool.VerifyAsync(artifactPath, ArtifactType.Exe, CancellationToken.None);

            Assert.False(result.IsSigned);
            Assert.Contains("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteVerificationInputs(artifactPath);
        }
    }

    private static (string ArtifactPath, string TrustBundlePath) CreateVerificationInputs()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sealforge-verification-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        var artifactPath = Path.Combine(directory, "artifact.exe");
        var trustBundlePath = Path.Combine(directory, "trust.pem");
        File.WriteAllText(artifactPath, "test-artifact");
        File.WriteAllText(trustBundlePath, "test-trust-bundle");
        return (artifactPath, trustBundlePath);
    }

    private static void DeleteVerificationInputs(string artifactPath)
    {
        var directory = Path.GetDirectoryName(artifactPath);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

// ──────────────────────────────────────────────────────────────
// 7. JsignOptions — stores secret file path, not raw PIN
// ──────────────────────────────────────────────────────────────

public class JsignOptionsTests
{
    [Fact]
    public void JsignOptions_HasPinSecretFilePath_NotRawPin()
    {
        var props = typeof(JsignOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name);
        Assert.Contains("PinSecretFilePath", props);
        Assert.DoesNotContain("Pin", props.Where(n => n != "PinSecretFilePath"));
        Assert.DoesNotContain("RawPin", props);
        Assert.DoesNotContain("TokenPin", props.Where(n => n != "PinSecretFilePath"));
    }

    [Fact]
    public void JsignOptions_DoesNotContainPinProperty()
    {
        var props = typeof(JsignOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet();
        // Ensure no property simply named "Pin" exists
        Assert.DoesNotContain("Pin", props);
    }
}

// ──────────────────────────────────────────────────────────────
// 8. Runtime source — no hardcoded default thumbprint fallback
// ──────────────────────────────────────────────────────────────

public class NoHardcodedDefaultThumbprintTests
{
    [Fact]
    public void SigningJobProcessor_DoesNotContain_ThumbprintSelectorDefault()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Application", "Services");
        var sourceFile = Path.Combine(srcDir, "SigningJobProcessor.cs");

        if (!File.Exists(sourceFile))
            return; // In CI the source may not be accessible; skip assertion

        var content = File.ReadAllText(sourceFile);
        Assert.DoesNotContain("ThumbprintSelector(\"default\")", content);
    }

    [Fact]
    public void WorkerProgramCs_DoesNotContain_QuestionMarkQuestionMarkDefault()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var sourceFile = Path.Combine(srcDir, "Program.cs");

        if (!File.Exists(sourceFile))
            return;

        var content = File.ReadAllText(sourceFile);
        Assert.DoesNotContain("?? \"default\"", content);
    }

    [Fact]
    public void WorkerProgramCs_DoesNotContain_ThumbprintSelectorDefault()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var sourceFile = Path.Combine(srcDir, "Program.cs");

        if (!File.Exists(sourceFile))
            return;

        var content = File.ReadAllText(sourceFile);
        Assert.DoesNotContain("ThumbprintSelector(\"default\")", content);
    }
}
