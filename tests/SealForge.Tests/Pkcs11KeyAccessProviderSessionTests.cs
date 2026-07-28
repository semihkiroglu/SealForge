#pragma warning disable CA1416 // This test is guarded by UnixFact.

using System.Diagnostics;
using SealForge.Application.Interfaces;
using SealForge.Pkcs11Probe;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class Pkcs11KeyAccessProviderSessionTests
{
    [UnixFact]
    public async Task SelectKeyAsync_WithAccessibleSoftHsmToken_AuthenticatesAndOpensSession()
    {
        if (!SoftHsmSession.IsAvailable())
            return;

        await using var token = await SoftHsmSession.CreateAsync();
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(typeof(Pkcs11ProbeMarker).Assembly.Location);
        startInfo.ArgumentList.Add(token.ModulePath);
        startInfo.ArgumentList.Add(token.PinFilePath);
        startInfo.ArgumentList.Add("test-token-key");
        startInfo.Environment["SOFTHSM2_CONF"] = token.ConfigurationPath;

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var standardOutput = await standardOutputTask;
        var standardError = await standardErrorTask;

        Assert.True(
            process.ExitCode == 0,
            $"PKCS#11 probe failed: {standardOutput}{standardError}");
    }

    private sealed class SoftHsmSession : IAsyncDisposable
    {
        private const string SoftHsmUtilityPath = "/usr/bin/softhsm2-util";
        private const string SoftHsmModulePath = "/usr/lib/softhsm/libsofthsm2.so";

        private readonly string _directory;
        private SoftHsmSession(string directory)
        {
            _directory = directory;
        }

        public string ModulePath => SoftHsmModulePath;
        public string PinFilePath => Path.Combine(_directory, "token-pin");
        public string ConfigurationPath => Path.Combine(_directory, "softhsm2.conf");

        public static bool IsAvailable() =>
            File.Exists(SoftHsmUtilityPath) && File.Exists(SoftHsmModulePath);

        public static async Task<SoftHsmSession> CreateAsync()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"sealforge-pkcs11-session-{Guid.NewGuid():N}");
            var session = new SoftHsmSession(directory);
            Directory.CreateDirectory(directory);

            try
            {
                var tokenDirectory = Path.Combine(directory, "tokens");
                Directory.CreateDirectory(tokenDirectory);
                await File.WriteAllTextAsync(
                    session.ConfigurationPath,
                    $"directories.tokendir = {tokenDirectory}{Environment.NewLine}objectstore.backend = file{Environment.NewLine}log.level = ERROR{Environment.NewLine}");

                var pin = $"p{Guid.NewGuid():N}";
                await File.WriteAllTextAsync(session.PinFilePath, pin);
                File.SetUnixFileMode(
                    session.PinFilePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);

                var startInfo = new ProcessStartInfo
                {
                    FileName = SoftHsmUtilityPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.Environment["SOFTHSM2_CONF"] = session.ConfigurationPath;
                startInfo.ArgumentList.Add("--init-token");
                startInfo.ArgumentList.Add("--free");
                startInfo.ArgumentList.Add("--label");
                startInfo.ArgumentList.Add("sealforge-pkcs11-test");
                startInfo.ArgumentList.Add("--so-pin");
                startInfo.ArgumentList.Add(pin);
                startInfo.ArgumentList.Add("--pin");
                startInfo.ArgumentList.Add(pin);

                using var process = new Process { StartInfo = startInfo };
                process.Start();
                await process.WaitForExitAsync();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("Unable to initialize an isolated SoftHSM test token.");

                return session;
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);

            return ValueTask.CompletedTask;
        }
    }
}
