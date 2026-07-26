using System.Diagnostics;

namespace SealForge.Application.Interfaces;

/// <summary>
/// Runs an external process without involving a shell. Implementations must preserve
/// the supplied argument list and stream standard output to the destination.
/// </summary>
public interface IExternalProcessRunner
{
    Task<ProcessExecutionResult> RunAsync(
        ProcessStartInfo startInfo,
        Stream? standardOutputDestination,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of an isolated external process invocation.
/// </summary>
public sealed record ProcessExecutionResult(
    int ExitCode,
    string StandardError,
    bool TimedOut,
    bool ExecutableNotFound = false);
