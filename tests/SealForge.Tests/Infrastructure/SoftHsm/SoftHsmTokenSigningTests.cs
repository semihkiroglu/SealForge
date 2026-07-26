using System.Diagnostics;

namespace SealForge.Tests.Infrastructure.SoftHsm;

/// <summary>
/// Integration tests for SoftHSM test token — verifies that the test token
/// created by setup.sh is usable for signing via PKCS#11.
/// </summary>
public sealed class SoftHsmTokenSigningTests : IAsyncLifetime
{
    private readonly SoftHsmTokenFixture _hsm = new();

    public async Task InitializeAsync()
    {
        await _hsm.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _hsm.DisposeAsync();
    }

    // ---- Token Accessibility -----------------------------------------------

    [Fact]
    public void TokenIsInitialized()
    {
        Assert.True(File.Exists(_hsm.Softhsm2Conf), "softhsm2.conf must exist");
        Assert.False(string.IsNullOrEmpty(_hsm.TokenLabel));
        Assert.False(string.IsNullOrEmpty(_hsm.TokenPin));
        Assert.False(string.IsNullOrEmpty(_hsm.CertId));
    }

    [Fact]
    public void TokenHasPrivateKey()
    {
        var result = RunPkcs11Tool(
            "--login", "--pin", _hsm.TokenPin,
            "--list-objects");

        Assert.Contains("Private Key Object", result);
        Assert.Contains("sealforge-test-key", result);
    }

    [Fact]
    public void TokenHasCertificate()
    {
        var result = RunPkcs11Tool(
            "--login", "--pin", _hsm.TokenPin,
            "--list-objects");

        Assert.Contains("Certificate Object", result);
        Assert.Contains("sealforge-test-cert", result);
    }

    // ---- Signing -----------------------------------------------------------

    [Fact]
    public void CanSignWithPkcs11()
    {
        // Create test data
        var testData = "sealforge-test-data-" + Guid.NewGuid().ToString("N");
        var dataFile = Path.GetTempFileName();
        var sigFile = Path.GetTempFileName();

        try
        {
            File.WriteAllText(dataFile, testData);

            // Sign
            RunPkcs11Tool(
                "--login", "--pin", _hsm.TokenPin,
                "--sign", "--mechanism", "SHA256-RSA-PKCS",
                "--id", _hsm.CertId,
                "--input", dataFile,
                "--output", sigFile);

            Assert.True(File.Exists(sigFile), "Signature file must exist");
            Assert.True(new FileInfo(sigFile).Length > 0, "Signature must not be empty");

            // Signature length for RSA-2048 is 256 bytes
            var sigLen = new FileInfo(sigFile).Length;
            Assert.Equal(256, sigLen);
        }
        finally
        {
            try { File.Delete(dataFile); } catch { }
            try { File.Delete(sigFile); } catch { }
        }
    }

    // ---- Jsign Integration (if available) ----------------------------------

    [Fact]
    public void CanSignWithJsign_IfAvailable()
    {
        if (!IsJsignAvailable())
            return; // skip — Jsign is optional in local dev

        var testFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(testFile, "sealforge-jsign-test-data");

            // Jsign command using PKCS#11
            var exitCode = RunProcess("jsign",
                "--storetype", "PKCS11",
                "--keystore", _hsm.Pkcs11ModulePath,
                "--alias", "sealforge-test-key",
                "--storepass", _hsm.TokenPin,
                testFile);

            Assert.Equal(0, exitCode);
        }
        finally
        {
            try { File.Delete(testFile); } catch { }
        }
    }

    // ---- Helpers -----------------------------------------------------------

    private string RunPkcs11Tool(params string[] args)
    {
        var allArgs = new List<string>
        {
            "--module", _hsm.Pkcs11ModulePath
        };
        allArgs.AddRange(args);

        return RunProcessAndCapture("pkcs11-tool", allArgs.ToArray());
    }

    private static string RunProcessAndCapture(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start {fileName}");

        proc.WaitForExit(30_000);
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(
                $"{fileName} failed (exit {proc.ExitCode}):\n{stderr}\n{stdout}");

        return stdout;
    }

    private static int RunProcess(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        proc!.WaitForExit(30_000);
        return proc.ExitCode;
    }

    private static bool IsJsignAvailable()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "jsign",
                Arguments = "--help",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            proc?.WaitForExit(5_000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
