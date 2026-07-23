using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SealForge.Worker.Jsign;

internal sealed class UnixFileOwnership : IUnixFileOwnership
{
    private const int AtFileDescriptorCurrentWorkingDirectory = -100;
    private const uint StatxUserId = 0x00000008;

    internal static IUnixFileOwnership Instance { get; } = new UnixFileOwnership();

    private UnixFileOwnership()
    {
    }

    public uint GetEffectiveUserId()
    {
        return GetEffectiveUserIdNative();
    }

    public uint GetFileOwnerUserId(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return GetLinuxFileOwnerUserId(filePath);
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return GetMacOsFileOwnerUserId(filePath);
        }

        throw new PlatformNotSupportedException(
            "Unix file ownership inspection is supported only on Linux and macOS.");
    }

    private static uint GetLinuxFileOwnerUserId(string filePath)
    {
        var result = Statx(
            AtFileDescriptorCurrentWorkingDirectory,
            filePath,
            flags: 0,
            StatxUserId,
            out var status);

        if (result != 0)
        {
            throw new IOException(
                $"Unable to inspect secret file ownership: {filePath}",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        if ((status.Mask & StatxUserId) == 0)
        {
            throw new IOException(
                $"The operating system did not return secret file ownership metadata: {filePath}");
        }

        return status.UserId;
    }

    private static uint GetMacOsFileOwnerUserId(string filePath)
    {
        // Read both streams concurrently to prevent a deadlock that can occur
        // when StandardOutput.ReadToEnd() and StandardError.ReadToEnd() are
        // called synchronously in sequence — if either pipe buffer fills up the
        // process blocks and neither read can complete.
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "/usr/bin/stat",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            ArgumentList = { "-f", "%u", filePath }
        }) ?? throw new IOException("Unable to start /usr/bin/stat.");

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();

        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();

        if (process.ExitCode != 0 ||
            !uint.TryParse(output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ownerUserId))
        {
            throw new IOException(
                $"Unable to inspect secret file ownership: {filePath}. {error.Trim()}");
        }

        return ownerUserId;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserIdNative();

    [DllImport("libc", EntryPoint = "statx", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int Statx(
        int directoryFileDescriptor,
        string path,
        int flags,
        uint mask,
        out StatxBuffer status);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)]
        internal uint Mask;

        [FieldOffset(20)]
        internal uint UserId;
    }
}
