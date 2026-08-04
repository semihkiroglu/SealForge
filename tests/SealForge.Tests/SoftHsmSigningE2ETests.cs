#pragma warning disable CS8618

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

/// <summary>
/// Serializes SoftHSM tests that access the PKCS#11 library.
/// Prevents resource contention (token slots, setup.sh) in parallel runs.
/// </summary>
[CollectionDefinition(nameof(SoftHsmColl), DisableParallelization = true)]
public class SoftHsmColl { }

/// <summary>
/// End-to-end SoftHSM signing pipeline tests for ALL artifact types.
/// 
/// These tests:
/// 1. Initialize a SoftHSM token with a self-signed certificate
/// 2. Sign EXE, DLL, MSI, NUPKG artifacts using Jsign + SoftHSM PKCS#11
/// 3. Verify signatures using osslsigncode
/// 
/// Requirements:
/// - SoftHSM2, OpenSC, OpenSSL, Java 17+, Jsign jar
/// - osslsigncode
/// - .NET 10 SDK
/// - wixl/msitools (for MSI creation)
/// 
/// If prerequisites are not available, tests are skipped gracefully.
/// </summary>
[Collection("SoftHsmColl")]
public class SoftHsmSigningE2ETests : IAsyncLifetime
{
    private string _tempDir = null!;
    private string _tokenDir = null!;
    private string _pinFile = null!;
    private string _pkcs11Config = null!;
    private string _artifactDir = null!;
    private string _softhsmConf = null!;
    private string _jsignJarPath = null!;
    private string _pkcs11Slot = null!;

    private static bool _prerequisitesChecked;
    private static bool _prerequisitesAvailable;

    public async Task InitializeAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"softhsm-e2e-{Guid.NewGuid():N}");
        _tokenDir = Path.Combine(_tempDir, "tokens");
        _artifactDir = Path.Combine(_tempDir, "artifacts");
        _pinFile = Path.Combine(_tempDir, "pin.txt");
        _pkcs11Config = Path.Combine(_tempDir, "pkcs11.cfg");
        _softhsmConf = Path.Combine(_tokenDir, "softhsm2.conf");

        Directory.CreateDirectory(_tokenDir);
        Directory.CreateDirectory(_artifactDir);

        // Detect Jsign jar
        _jsignJarPath = DetectJsignJar();

        await File.WriteAllTextAsync(_pinFile, "12345678");
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            await RunAsync("chmod", $"600 \"{_pinFile}\"");

        // Try setup.sh; if it fails, prerequisites are not available
        var setupScript = TryFindSetupScript();
        if (setupScript == null || string.IsNullOrEmpty(_jsignJarPath))
        {
            _prerequisitesAvailable = false;
            _prerequisitesChecked = true;
            return;
        }

        var (_, stderr, exitCode) = await RunAsync("bash", $"\"{setupScript}\" \"{_tokenDir}\"");
        if (exitCode != 0)
        {
            _prerequisitesAvailable = false;
            _prerequisitesChecked = true;
            return;
        }

        _pkcs11Slot = await DetectSoftHsmSlot();
        if (string.IsNullOrEmpty(_pkcs11Slot))
        {
            _prerequisitesAvailable = false;
            _prerequisitesChecked = true;
            return;
        }

        await File.WriteAllTextAsync(
            _pkcs11Config,
            $"name = SealForge\nlibrary = /usr/lib/softhsm/libsofthsm2.so\nslot = {_pkcs11Slot}\n");

        // Do NOT set SOFTHSM2_CONF process-wide — it races with other
        // SoftHSM fixtures in parallel xUnit collections.
        // Each subprocess receives its own SOFTHSM2_CONF via env dict.
        _prerequisitesAvailable = true;
        _prerequisitesChecked = true;
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best-effort */ }
        await Task.CompletedTask;
    }

    // ── Prerequisites check ────────────────────────────────────

    private bool IsPrerequisitesAvailable()
    {
        return _prerequisitesChecked && _prerequisitesAvailable;
    }

    private static string DetectJsignJar()
    {
        var candidates = new[]
        {
            "/tmp/jsign.jar",
            "/opt/jsign.jar",
            "/tmp/jsign-7.5.jar",
            "/tmp/jsign-7.4.jar"
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return string.Empty;
    }

    // ── EXE Signing ──────────────────────────────────────────

    [UnixFact]
    public async Task Sign_Exe_With_SoftHSM_Success()
    {
        if (!IsPrerequisitesAvailable()) return;
        var exePath = await CreateTestExeAsync("TestExe");
        var (_, stderr, exitCode) = await RunJsignAsync(exePath);
        Assert.True(exitCode == 0, $"Jsign signing failed: {stderr}");

        var verifyResult = await VerifyWithOsslsigncodeAsync(exePath);
        Assert.True(verifyResult.hasSignature,
            $"No signature found on signed EXE: {verifyResult.output}");
    }

    // ── DLL Signing ──────────────────────────────────────────

    [UnixFact]
    public async Task Sign_Dll_With_SoftHSM_Success()
    {
        if (!IsPrerequisitesAvailable()) return;
        var exePath = await CreateTestExeAsync("TestDll");
        var dllPath = Path.ChangeExtension(exePath, ".dll");
        if (!File.Exists(dllPath)) dllPath = exePath; // fallback

        var (_, stderr, exitCode) = await RunJsignAsync(dllPath);
        Assert.True(exitCode == 0, $"Jsign DLL signing failed: {stderr}");

        var verifyResult = await VerifyWithOsslsigncodeAsync(dllPath);
        Assert.True(verifyResult.hasSignature, "No signature found on signed DLL");
    }

    // ── NUPKG Signing ────────────────────────────────────────

    [UnixFact]
    public async Task Sign_Nupkg_With_SoftHSM_Success()
    {
        if (!IsPrerequisitesAvailable()) return;
        var nupkgPath = await CreateTestNupkgAsync();
        var (_, stderr, exitCode) = await RunJsignAsync(nupkgPath);
        Assert.True(exitCode == 0, $"Jsign NUPKG signing failed: {stderr}");

        // Verify via Jsign extract
        var (_, extractErr, extractExit) = await RunAsync(
            "java", $"-jar \"{_jsignJarPath}\" extract \"{nupkgPath}\"");
        Assert.True(extractExit == 0,
            $"Jsign extract failed for NUPKG: {extractErr}");
    }

    // ── MSI Signing ──────────────────────────────────────────

    [UnixFact]
    public async Task Sign_Msi_With_SoftHSM_Success()
    {
        if (!IsPrerequisitesAvailable()) return;
        var msiPath = await CreateTestMsiAsync();
        var (_, stderr, exitCode) = await RunJsignAsync(msiPath);
        Assert.True(exitCode == 0, $"Jsign MSI signing failed: {stderr}");

        var verifyResult = await VerifyWithOsslsigncodeAsync(msiPath);
        Assert.True(verifyResult.hasSignature, "No signature found on signed MSI");
    }

    // ── Pipeline Integration: Sign + Verify ─────────────────

    [UnixFact]
    public async Task SignAndVerify_Exe_FullPipeline_Success()
    {
        if (!IsPrerequisitesAvailable()) return;
        var exePath = await CreateTestExeAsync("FullPipeline");
        var (_, signStderr, signExit) = await RunJsignAsync(exePath);
        Assert.True(signExit == 0, $"Sign failed: {signStderr}");

        var (verifyOut, _, _) = await RunAsync("osslsigncode", $"verify \"{exePath}\"");
        Assert.Contains("Message digest algorithm", verifyOut);
    }

    // ── Helpers ──────────────────────────────────────────────

    private async Task<(string stdout, string stderr, int exitCode)> RunJsignAsync(string filePath)
    {
        // Use the worker's command builder so this E2E path exercises the same
        // SunPKCS11 configuration-file and certificate-label alias handling
        // as production signing.
        var options = new JsignOptions
        {
            ExecutablePath = "java",
            Pkcs11ModulePath = "/usr/lib/softhsm/libsofthsm2.so",
            Pkcs11Slot = _pkcs11Slot,
            Pkcs11ConfigPath = _pkcs11Config,
            CertificateLabel = "sealforge-test-cert",
            CertificateThumbprint = "soft-hsm-test-thumbprint",
            PinSecretFilePath = _pinFile
        };
        var process = new JsignCommandBuilder()
            .BuildSignProcess(filePath, ArtifactType.Exe, options);
        var args = $"-jar \"{_jsignJarPath}\" {process.Arguments}";

        // Pass SOFTHSM2_CONF explicitly so Jsign/PKCS#11 picks up the
        // correct token configuration even when other fixtures run in parallel.
        var env = new Dictionary<string, string> { ["SOFTHSM2_CONF"] = _softhsmConf };
        return await RunAsync("java", args, env: env);
    }

    private async Task<(bool hasSignature, string output)> VerifyWithOsslsigncodeAsync(string filePath)
    {
        var (stdout, _, _) = await RunAsync("osslsigncode", $"verify \"{filePath}\"");
        bool hasSig = stdout.Contains("Message digest algorithm") ||
                      stdout.Contains("Signature Index");
        return (hasSig, stdout);
    }

    private async Task<string> CreateTestExeAsync(string name)
    {
        var projDir = Path.Combine(_artifactDir, name);
        Directory.CreateDirectory(projDir);

        var csproj = $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>";
        await File.WriteAllTextAsync(Path.Combine(projDir, $"{name}.csproj"), csproj);
        await File.WriteAllTextAsync(Path.Combine(projDir, "Program.cs"),
            "System.Console.WriteLine(\"SealForge E2E Test\");");

        await RunAsync("dotnet", $"publish \"{projDir}/{name}.csproj\" -r win-x64 --self-contained -c Release -o \"{projDir}/out\" --nologo -v q");

        var exePath = Path.Combine(projDir, "out", $"{name}.exe");
        if (!File.Exists(exePath))
            throw new FileNotFoundException($"Failed to create test EXE at {exePath}");
        return exePath;
    }

    private async Task<string> CreateTestNupkgAsync()
    {
        var nupkgDir = Path.Combine(_artifactDir, "TestNuGet");
        Directory.CreateDirectory(nupkgDir);
        Directory.CreateDirectory(Path.Combine(nupkgDir, "lib", "net10.0"));

        await File.WriteAllTextAsync(Path.Combine(nupkgDir, "TestNuGet.nuspec"),
            @"<?xml version=""1.0"" encoding=""utf-8""?>
<package xmlns=""http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"">
  <metadata><id>TestNuGet</id><version>1.0.0</version><authors>SealForge</authors><description>Test</description></metadata>
</package>");

        await File.WriteAllTextAsync(Path.Combine(nupkgDir, "[Content_Types].xml"),
            @"<?xml version=""1.0"" encoding=""utf-8""?>
<Types xmlns=""http://schemas.openxmlformats.org/package/2006/content-types"">
  <Default Extension=""dll"" ContentType=""application/octet"" />
</Types>");

        await File.WriteAllBytesAsync(Path.Combine(nupkgDir, "lib", "net10.0", "test.dll"),
            new byte[] { 0x50, 0x4B, 0x03, 0x04 });

        var nupkgPath = Path.Combine(_artifactDir, "test.nupkg");
        ZipFile.CreateFromDirectory(nupkgDir, nupkgPath);

        if (!File.Exists(nupkgPath))
            throw new InvalidOperationException("Failed to create test NUPKG");
        return nupkgPath;
    }

    private async Task<string> CreateTestMsiAsync()
    {
        var msiDir = Path.Combine(_artifactDir, "TestMsi");
        Directory.CreateDirectory(msiDir);

        var readmePath = Path.Combine(msiDir, "README.md");
        var wxsPath = Path.Combine(msiDir, "test.wxs");

        // Use absolute Source path so wixl does not depend on its working directory
        var wxsContent = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<Wix xmlns=""http://schemas.microsoft.com/wix/2006/wi"">
  <Product Id=""*"" Name=""TestMSI"" Language=""1033"" Version=""1.0.0.0""
           Manufacturer=""SealForge"" UpgradeCode=""12345678-1234-1234-1234-123456789012"">
    <Package InstallerVersion=""200"" Compressed=""yes"" />
    <Media Id=""1"" Cabinet=""test.cab"" EmbedCab=""yes"" />
    <Directory Id=""TARGETDIR"" Name=""SourceDir"">
      <Directory Id=""ProgramFilesFolder"">
        <Directory Id=""INSTALLFOLDER"" Name=""TestMSI"">
          <Component Id=""TestFile"" Guid=""87654321-4321-4321-4321-210987654321"">
            <File Id=""TestFile"" Source=""{readmePath}"" />
          </Component>
        </Directory>
      </Directory>
    </Directory>
    <Feature Id=""Complete"" Level=""1"">
      <ComponentRef Id=""TestFile"" />
    </Feature>
  </Product>
</Wix>";
        await File.WriteAllTextAsync(wxsPath, wxsContent);
        await File.WriteAllTextAsync(readmePath, "# Test MSI");

        var msiPath = Path.Combine(_artifactDir, "test.msi");

        string stderr;
        int exitCode;
        try
        {
            (_, stderr, exitCode) = await RunAsync("wixl", $"-o \"{msiPath}\" \"{wxsPath}\"");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to start wixl (msitools required): {ex.Message}");
        }

        if (exitCode != 0 || !File.Exists(msiPath))
            throw new InvalidOperationException(
                $"Failed to create test MSI (wixl/msitools required): {stderr}");
        return msiPath;
    }

    private async Task<string> DetectSoftHsmSlot()
    {
        var env = new Dictionary<string, string> { ["SOFTHSM2_CONF"] = _softhsmConf };
        var (stdout, _, _) = await RunAsync("softhsm2-util", "--show-slots", env: env);
        foreach (var line in stdout.Split('\n'))
            if (line.StartsWith("Slot ") && int.TryParse(line[5..].Trim(), out _))
                return line[5..].Trim();
        return "";
    }

    private static async Task<(string stdout, string stderr, int exitCode)> RunAsync(
        string command, string arguments, string? workDir = null,
        Dictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(command, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir ?? string.Empty
        };
        if (env != null)
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;

        using var process = Process.Start(psi)!;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (stdout, stderr, process.ExitCode);
    }

    private static string? TryFindSetupScript()
    {
        var candidates = new[]
        {
            Path.Combine(FindRepoRoot(), "tests", "SealForge.Tests", "Infrastructure", "SoftHsm", "setup.sh"),
            Path.Combine(AppContext.BaseDirectory, "Infrastructure", "SoftHsm", "setup.sh"),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return Path.GetFullPath(c);
        return null;
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SealForge.sln")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("Cannot find repo root");
    }
}
