// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Threading.Tasks;

namespace Denice.TestHelpers;

/// <summary>
/// A process a test fixture started for itself through <see cref="TestProcess.Start"/>: a private daemon, a system tool, or
/// a child of the test assembly. It is the test-only process owner (DN0011's second Process row, beside the product's
/// Linux helper owner), so no test reaches <c>System.Diagnostics.Process</c> directly. A redirected standard stream is the
/// raw pipe; reading text from it is the caller's (copy it into a <see cref="MemoryStream"/> and decode it), because the
/// text wrappers belong to this owner alone.
/// </summary>
public interface ITestProcess : IDisposable
{
    /// <summary>Gets the operating system's id for the process.</summary>
    int Id { get; }

    /// <summary>Gets a value indicating whether the process has exited.</summary>
    bool HasExited { get; }

    /// <summary>Gets the exit code once the process has exited; null while it runs.</summary>
    int? ExitCode { get; }

    /// <summary>Gets the process's standard input pipe.</summary>
    /// <exception cref="InvalidOperationException">The process was started without <see cref="TestProcessStart.RedirectInput"/>.</exception>
    Stream StandardInput { get; }

    /// <summary>Gets the process's standard output pipe.</summary>
    /// <exception cref="InvalidOperationException">The process was started without <see cref="TestProcessStart.RedirectOutput"/>.</exception>
    Stream StandardOutput { get; }

    /// <summary>Gets the process's standard error pipe.</summary>
    /// <exception cref="InvalidOperationException">The process was started without <see cref="TestProcessStart.RedirectError"/>.</exception>
    Stream StandardError { get; }

    /// <summary>Waits for the process to exit, within a bound measured on the given clock.</summary>
    /// <param name="bound">How long to wait.</param>
    /// <param name="clock">The clock the bound is measured on.</param>
    /// <returns>The process's exit code.</returns>
    /// <exception cref="TimeoutException">The process was still running when the bound passed; it is left running.</exception>
    Task<int> WaitForExitAsync(TimeSpan bound, TimeProvider clock);

    /// <summary>Ends the process at once.</summary>
    /// <param name="entireTree">Whether to end the process's descendants too.</param>
    void Kill(bool entireTree);
}
