using System.Runtime.InteropServices;
using SealForge.Application.Dtos;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Executes the native PC/SC probe inside the short-lived probe child.
/// </summary>
internal static class PcscReachabilityChildProcess
{
    private const uint ScardScopeSystem = 2;
    private static readonly TimeSpan NativeProbeTimeout = TimeSpan.FromSeconds(2);

    public static int Run(string? socketPath = null)
    {
        if (!string.IsNullOrWhiteSpace(socketPath))
            Environment.SetEnvironmentVariable("PCSCLITE_CSOCK_NAME", socketPath);

        var result = ProbeWithProcessLocalTimeout();
        Console.Out.Write(result switch
        {
            PcscDiagnosticStatus.NotApplicable => nameof(PcscDiagnosticStatus.NotApplicable),
            PcscDiagnosticStatus.NotConfigured => nameof(PcscDiagnosticStatus.NotConfigured),
            PcscDiagnosticStatus.SocketMissing => nameof(PcscDiagnosticStatus.SocketMissing),
            PcscDiagnosticStatus.ConnectionFailed => nameof(PcscDiagnosticStatus.ConnectionFailed),
            PcscDiagnosticStatus.Reachable => nameof(PcscDiagnosticStatus.Reachable),
            _ => nameof(PcscDiagnosticStatus.Unknown)
        });
        return 0;
    }

    private static PcscDiagnosticStatus ProbeWithProcessLocalTimeout()
    {
        var result = PcscDiagnosticStatus.Unknown;
        var nativeProbe = new Thread(() => result = EstablishContext())
        {
            IsBackground = true,
            Name = "sealforge-pcsc-native-probe"
        };
        nativeProbe.Start();

        // The native call has no cancellation parameter. If it does not return,
        // this background thread is abandoned and the child exits, which is the
        // hard termination boundary for the unmanaged operation.
        return nativeProbe.Join(NativeProbeTimeout)
            ? result
            : PcscDiagnosticStatus.ConnectionFailed;
    }

    private static PcscDiagnosticStatus EstablishContext()
    {
        try
        {
            var result = SCardEstablishContext(
                ScardScopeSystem,
                IntPtr.Zero,
                IntPtr.Zero,
                out var context);

            if (result != 0 || context == IntPtr.Zero)
                return PcscDiagnosticStatus.ConnectionFailed;

            try
            {
                return PcscDiagnosticStatus.Reachable;
            }
            finally
            {
                _ = SCardReleaseContext(context);
            }
        }
        catch (DllNotFoundException)
        {
            return PcscDiagnosticStatus.Unknown;
        }
        catch (EntryPointNotFoundException)
        {
            return PcscDiagnosticStatus.Unknown;
        }
        catch (BadImageFormatException)
        {
            return PcscDiagnosticStatus.Unknown;
        }
        catch
        {
            return PcscDiagnosticStatus.ConnectionFailed;
        }
    }

    [DllImport(
        "libpcsclite.so.1",
        EntryPoint = "SCardEstablishContext",
        CallingConvention = CallingConvention.Cdecl,
        ExactSpelling = true)]
    private static extern int SCardEstablishContext(
        uint scope,
        IntPtr reserved1,
        IntPtr reserved2,
        out IntPtr context);

    [DllImport(
        "libpcsclite.so.1",
        EntryPoint = "SCardReleaseContext",
        CallingConvention = CallingConvention.Cdecl,
        ExactSpelling = true)]
    private static extern int SCardReleaseContext(IntPtr context);
}
