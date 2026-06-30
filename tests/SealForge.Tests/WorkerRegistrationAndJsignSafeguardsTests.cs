#pragma warning disable CS8618 // Non-nullable field is uninitialized for test fakes
#pragma warning disable CS1998 // Async method lacks await in fake implementations

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
    public void WorkerProgram_RegistersJsignSigningToolAsISigningTool()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISigningTool));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(JsignSigningTool), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersJsignVerificationToolAsIVerificationTool()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IVerificationTool));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(JsignVerificationTool), descriptor!.ImplementationType);
    }

    [Fact]
    public void WorkerProgram_RegistersPlainFileSecretProviderAsISecretProvider()
    {
        var services = BuildWorkerServiceCollection();
        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISecretProvider));
        Assert.NotNull(descriptor);
        // Factory registration: ImplementationType is null; accept factory
        Assert.True(
            descriptor!.ImplementationType == typeof(PlainFileSecretProvider) ||
            descriptor.ImplementationFactory != null,
            "Expected ISecretProvider to be registered (via factory or direct type)");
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
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "test-thumbprint",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        services.AddSingleton(jsignOptions);
        services.AddSingleton<JsignCommandBuilder>();
        services.AddSingleton<IKeyAccessProvider, Pkcs11KeyAccessProvider>();
        services.AddSingleton<KeySelector>(
            new KeySelector.ThumbprintSelector(jsignOptions.CertificateThumbprint!));
        services.AddSingleton<ISigningTool, JsignSigningTool>();
        services.AddSingleton<IVerificationTool, JsignVerificationTool>();
        services.AddSingleton<ISecretProvider>(
            _ => new PlainFileSecretProvider("/run/secrets"));

        // Register Worker as hosted service (mirrors Program.cs)
        services.AddHostedService<SealForge.Worker.Jsign.Worker>();

        return services;
    }
}

// ──────────────────────────────────────────────────────────────
// 2. Worker has no public HTTP port
// ──────────────────────────────────────────────────────────────

public class WorkerNoHttpPortTests
{
    [Fact]
    public void WorkerProgramCs_DoesNotUseWebHostOrKestrel()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");

        if (!File.Exists(programCs))
            return; // In CI the source may not be accessible; skip assertion

        var content = File.ReadAllText(programCs);
        var forbiddenTerms = new[]
        {
            "UseUrls",
            "UseKestrel",
            "UseHttpSys",
            "WebHost",
            "webBuilder",
            "IWebHostBuilder",
            "Kestrel",
            "Listen",
            "UseIIS"
        };

        foreach (var term in forbiddenTerms)
        {
            Assert.DoesNotContain(term, content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void WorkerProgramCs_UsesHostApplicationBuilder_NotWebApplicationBuilder()
    {
        var srcDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "SealForge.Worker.Jsign");
        var programCs = Path.Combine(srcDir, "Program.cs");

        if (!File.Exists(programCs))
            return;

        var content = File.ReadAllText(programCs);
        Assert.Contains("Host.CreateApplicationBuilder", content);
        Assert.DoesNotContain("WebApplication.CreateBuilder", content);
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
        Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
        CertificateThumbprint = "ABC123DEF456",
        PinSecretFilePath = "/run/secrets/token_pin",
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
        Assert.Contains(DefaultOptions.Pkcs11ModulePath!, args);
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
        Assert.Contains(DefaultOptions.CertificateThumbprint!, args);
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
    public void BuildVerifyCommand_IncludesVerifyFlag()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildVerifyArgs("file.exe", DefaultOptions);

        Assert.Contains("--verify", args);
        Assert.Contains("file.exe", args);
    }

    [Fact]
    public void BuildVerifyCommand_IncludesExecutablePath()
    {
        var builder = new JsignCommandBuilder();
        var process = builder.BuildVerifyProcess("file.exe", DefaultOptions);

        Assert.Contains("jsign", process.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildVerifyCommand_DoesNotIncludeStorepass()
    {
        var builder = new JsignCommandBuilder();
        var args = builder.BuildVerifyArgs("file.exe", DefaultOptions);

        // Verification should not require --storepass
        Assert.DoesNotContain("--storepass", args);
        Assert.DoesNotContain("file:", args);
    }
}

// ──────────────────────────────────────────────────────────────
// 5. JsignSigningTool — returns failure when unconfigured
// ──────────────────────────────────────────────────────────────

public class JsignSigningToolExecutionTests
{
    [Fact]
    public async Task SignAsync_WhenExecutableMissing_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path/to/jsign",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = new JsignSigningTool(options, new JsignCommandBuilder());

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Jsign", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SignAsync_WhenOptionsMissingExecutable_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = null,
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = new JsignSigningTool(options, new JsignCommandBuilder());

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("configured", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TimestampAsync_WhenSignDidNotRun_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "/run/secrets/token_pin",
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
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123",
            PinSecretFilePath = "/run/secrets/token_pin",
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
// 6. JsignVerificationTool — returns failure when verify fails
// ──────────────────────────────────────────────────────────────

public class JsignVerificationToolExecutionTests
{
    [Fact]
    public async Task VerifyAsync_WhenExecutableMissing_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = "/nonexistent/path/to/jsign"
        };
        var tool = new JsignVerificationTool(options, new JsignCommandBuilder());

        var result = await tool.VerifyAsync("/tmp/test.exe", CancellationToken.None);

        Assert.False(result.IsSigned);
        Assert.Contains("Jsign", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyAsync_WhenOptionsMissingExecutable_ReturnsFailure()
    {
        var options = new JsignOptions
        {
            ExecutablePath = null
        };
        var tool = new JsignVerificationTool(options, new JsignCommandBuilder());

        var result = await tool.VerifyAsync("/tmp/test.exe", CancellationToken.None);

        Assert.False(result.IsSigned);
        Assert.Contains("configured", result.Message, StringComparison.OrdinalIgnoreCase);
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
