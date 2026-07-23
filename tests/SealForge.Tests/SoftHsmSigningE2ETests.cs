#pragma warning disable CS8618

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SealForge.Tests;

/// <summary>
/// End-to-end SoftHSM signing pipeline tests.
/// 
/// These tests:
/// 1. Initialize a SoftHSM token with a self-signed certificate
/// 2. Sign EXE/DLL/NUPKG artifacts using Jsign + SoftHSM PKCS#11
/// 3. Verify signatures using osslsigncode
/// </summary>
public class SoftHsmSigningE2ETests : IAsyncLifetime
{
    private string _tempDir = null!;
    private string _tokenDir = null!;
    private string _pinFile = null!;
    private string _pkcs11Cfg = null!;
    private string _artifactDir = null!;
    private string _softhsmConf = null!;

    public async Task InitializeAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"softhsm-e2e-{Guid.NewGuid():N}");
        _tokenDir = Path.Combine(_tempDir, "tokens");
        _artifactDir = Path.Combine(_tempDir, "artifacts");
        _pinFile = Path.Combine(_tempDir, "pin.txt");
        _pkcs11Cfg = Path.Combine(_tempDir, "pkcs11.cfg");
        _softhsmConf = Path.Combine(_tokenDir, "softhsm2.conf");

        Directory.CreateDirectory(_tokenDir);
        Directory.CreateDirectory(_artifactDir);

        await File.WriteAllTextAsync(_pinFile, "12345678");
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            await RunAsync("chmod", $"600 \"{_pinFile}\"");

        var setupScript = FindSetupScript();
        var (stdout, stderr, exitCode) = await RunAsync("bash", $"\"{setupScript}\" \"{_tokenDir}\"");

        if (exitCode != 0)
            throw new InvalidOperationException($"setup.sh failed: {stderr}");

        var slot = await DetectSoftHsmSlot();
        if (string.IsNullOrEmpty(slot))
            throw new InvalidOperationException("Could not detect SoftHSM slot");

        var pkcs11CfgContent = $"name = SoftHSM\nlibrary = /usr/lib/softhsm/libsofthsm2.so\nslot = {slot}\n";
        await File.WriteAllTextAsync(_pkcs11Cfg, pkcs11CfgContent);

        Environment.SetEnvironmentVariable("SOFTHSM2_CONF", _softhsmConf);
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

    [UnixFact]
    public async Task Sign_Exe_With_SoftHSM_Success()
    {
        var exePath = await CreateTestExeAsync("TestExe");
        var (_, stderr, exitCode) = await RunJsignAsync(exePath);
        Assert.True(exitCode == 0, $"Jsign signing failed: {stderr}");

        var verifyResult = await VerifyWithOsslsigncodeAsync(exePath);
        Assert.True(verifyResult.hasSignature, $"No signature found on signed EXE: {verifyResult.output}");
    }

    [UnixFact]
    public async Task Sign_Dll_With_SoftHSM_Success()
    {
        var exePath = await CreateTestExeAsync("TestDll");
        var dllPath = Path.ChangeExtension(exePath, ".dll");
        if (!File.Exists(dllPath)) dllPath = exePath; // fallback

        var (_, stderr, exitCode) = await RunJsignAsync(dllPath);
        Assert.True(exitCode == 0, $"Jsign DLL signing failed: {stderr}");

        var verifyResult = await VerifyWithOsslsigncodeAsync(dllPath);
        Assert.True(verifyResult.hasSignature, "No signature found on signed DLL");
    }

    [UnixFact]
    public async Task Sign_Nupkg_With_SoftHSM_Success()
    {
        var nupkgPath = await CreateTestNupkgAsync();
        var (_, stderr, exitCode) = await RunJsignAsync(nupkgPath);
        Assert.True(exitCode == 0, $"Jsign NUPKG signing failed: {stderr}");
    }

    [UnixFact]
    public async Task SignAndVerify_Exe_FullPipeline_Success()
    {
        var exePath = await CreateTestExeAsync("FullPipeline");
        var (_, signStderr, signExit) = await RunJsignAsync(exePath);
        Assert.True(signExit == 0, $"Sign failed: {signStderr}");

        var (verifyOut, _, _) = await RunAsync("osslsigncode", $"verify \"{exePath}\"");
        Assert.Contains("Message digest algorithm", verifyOut);
    }

    private async Task<(string stdout, string stderr, int exitCode)> RunJsignAsync(string filePath)
    {
        var args = $"-jar /opt/jsign.jar " +
                   $"--keystore \"{_pkcs11Cfg}\" " +
                   $"--storetype PKCS11 " +
                   $"--alias \"sealforge-test-cert\" " +
                   $"--storepass \"file:{_pinFile}\" " +
                   $"\"{filePath}\"";
        return await RunAsync("java", args);
    }

    private async Task<(bool hasSignature, string output)> VerifyWithOsslsigncodeAsync(string filePath)
    {
        var (stdout, _, _) = await RunAsync("osslsigncode", $"verify \"{filePath}\"");
        bool hasSig = stdout.Contains("Message digest algorithm") || stdout.Contains("Signature Index");
        return (hasSig, stdout);
    }

    private async Task<string> CreateTestExeAsync(string name)
    {
        var projDir = Path.Combine(_artifactDir, name);
        Directory.CreateDirectory(projDir);

        var csproj = $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>";
        await File.WriteAllTextAsync(Path.Combine(projDir, $"{name}.csproj"), csproj);
        await File.WriteAllTextAsync(Path.Combine(projDir, "Program.cs"), "System.Console.WriteLine(\"SealForge E2E Test\");");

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
        var (_, _, exitCode) = await RunAsync("zip", $"-qr \"{nupkgPath}\" .", nupkgDir);
        if (exitCode != 0 || !File.Exists(nupkgPath))
            throw new InvalidOperationException("Failed to create test NUPKG (zip required)");
        return nupkgPath;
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

    private static string FindSetupScript()
    {
        var candidates = new[]
        {
            Path.Combine(FindRepoRoot(), "tests", "SealForge.Tests", "Infrastructure", "SoftHsm", "setup.sh"),
            Path.Combine(AppContext.BaseDirectory, "Infrastructure", "SoftHsm", "setup.sh"),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return Path.GetFullPath(c);
        throw new FileNotFoundException("Cannot find setup.sh");
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SealForge.sln")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new DirectoryNotFoundException("Cannot find repo root");
    }
}
