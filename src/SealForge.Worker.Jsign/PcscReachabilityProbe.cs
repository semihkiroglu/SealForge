using System.Runtime.InteropServices;
using SealForge.Application.Dtos;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Performs the active PC/SC reachability check used by token diagnostics.
/// </summary>
public interface IPcscReachabilityProbe
{
    Task<PcscDiagnosticStatus> ProbeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Establishes and releases a system PC/SC context without opening a card session.
/// </summary>
public sealed class LibPcscReachabilityProbe : IPcscReachabilityProbe
{
    private const uint ScardScopeSystem = 2;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    public async Task<PcscDiagnosticStatus> ProbeAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // SCardEstablishContext has no cancellation or timeout parameter. Run the
        // short native call away from the request thread and bound the await. The
        // native operation releases any context it establishes before completing.
        var probeTask = Task.Run(EstablishContext, CancellationToken.None);
        try
        {
            return await probeTask.WaitAsync(ProbeTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return PcscDiagnosticStatus.ConnectionFailed;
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
