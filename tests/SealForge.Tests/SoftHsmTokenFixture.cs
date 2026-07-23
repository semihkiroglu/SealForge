using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SealForge.Tests;

public class SoftHsmTokenFixture : IAsyncDisposable
{
    public string TempDir { get; }
    public string TokenDir { get; }
    public string SofthsmConf { get; }
    public string PinFile { get; }
    public string Pin { get; } = "12345678";
    public string TokenLabel { get; } = "SealForgeTest";
    public string Slot { get; private set; } = "";

    public SoftHsmTokenFixture()
    {
        TempDir = Path.Combine(Path.GetTempPath(), $"softhsm-fixture-{Guid.NewGuid():N}");
        TokenDir = Path.Combine(TempDir, "tokens");
        SofthsmConf = Path.Combine(TokenDir, "softhsm2.conf");
        PinFile = Path.Combine(TempDir, "pin.txt");
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(TokenDir);
        await File.WriteAllTextAsync(PinFile, Pin);
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            Process.Start("chmod", $"600 \"{PinFile}\"");

        var setupScript = FindSetupScript();
        var psi = new ProcessStartInfo("bash", $"\"{setupScript}\" \"{TokenDir}\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        using var process = Process.Start(psi)!;
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"setup.sh failed: {stderr}");

        Environment.SetEnvironmentVariable("SOFTHSM2_CONF", SofthsmConf);
        Slot = await DetectSlotAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); } catch { }
        await Task.CompletedTask;
    }

    private async Task<string> DetectSlotAsync()
    {
        var psi = new ProcessStartInfo("softhsm2-util", "--show-slots")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        };
        psi.Environment["SOFTHSM2_CONF"] = SofthsmConf;
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        foreach (var line in stdout.Split('\n'))
            if (line.StartsWith("Slot ") && int.TryParse(line[5..].Trim(), out _))
                return line[5..].Trim();
        return "";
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
