// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Runs one named native fixture scenario in a bounded child of this test assembly's own executable, so the
/// scenario executes on that child's OS main thread. The child's output is kept as <c>execution.log</c>; a child that
/// outlives its bound, or that reported its failure and is still shutting down <see cref="ShutdownAfterFailureTimeout"/>
/// later, is handed to the platform's hang capture and then killed. It is a real-time fixture: the caller's layer falls
/// through to production, whose real clock bounds the child.</summary>
internal static class FixtureChildProcess
{
    /// <summary>The exit code of a fixture child whose Main ended with a managed exception, which it reported first.</summary>
    internal const int FailedExitCode = 3;

    /// <summary>What a fixture child's failure report starts with, on its standard output.</summary>
    internal const string FailurePrefix = "Fixture child failed: ";

    /// <summary>The bound for stopping a child and draining its output.</summary>
    internal static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The bound for a child's shutdown once it reported its failure: closing the browser (at most ten seconds), finishing
    /// the recording and CEF's shutdown. On the Windows GPU VM, a screen child whose start failed at 32.7 s was still
    /// shutting down when the 90 s fixture bound stopped it (run 50132251711).
    /// </summary>
    internal static readonly TimeSpan ShutdownAfterFailureTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FixtureTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Runs a fixture child's Main. A managed exception it ends with is written to the child's log and standard
    /// error, and the child exits with <see cref="FailedExitCode"/> instead of the runtime's unhandled-exception abort. A
    /// native crash is not a managed exception and is left as it is.</summary>
    /// <param name="main">The child's Main body, returning its exit code.</param>
    /// <returns>The body's exit code, or <see cref="FailedExitCode"/> when it threw.</returns>
    internal static int RunMain(Func<int> main)
    {
        ArgumentNullException.ThrowIfNull(main);
        try
        {
            return main();
        }
        catch (Exception error) when (Report(error))
        {
            return FailedExitCode;
        }
    }

    /// <summary>Runs the scenario in a child as <see cref="RunAsync"/> does and fails the test unless the child exits 0,
    /// with the child's standard error in the failure message.</summary>
    /// <param name="output">The test log that also receives the child's output.</param>
    /// <param name="scenario">The scenario name the child's Main dispatches.</param>
    /// <param name="directory">The artifact directory, created here and passed to the child.</param>
    /// <param name="removedEnvironment">The inherited environment variables the child must not see.</param>
    /// <param name="captureHang">Records a timed-out child's state from its process id and the artifact directory; best effort, it must not throw.</param>
    /// <param name="addedEnvironment">The environment variables the child is given; none when null.</param>
    /// <returns>The fixture run.</returns>
    internal static async Task RunToSuccessAsync(ITestOutputHelper output, string scenario, string directory, IReadOnlyList<string> removedEnvironment, Func<int, string, Task> captureHang, IReadOnlyDictionary<string, string>? addedEnvironment = null)
    {
        ChildExit exit = await RunChildAsync(output, scenario, directory, removedEnvironment, captureHang, addedEnvironment).ConfigureAwait(false);
        Assert.True(exit.ExitCode == 0, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The fixture child for {scenario} exited {exit.ExitCode}: {exit.Error}"));
    }

    /// <summary>Starts the scenario in a child of this assembly's executable and waits for it within the fixture bound.</summary>
    /// <param name="output">The test log that also receives the child's output.</param>
    /// <param name="scenario">The scenario name the child's Main dispatches.</param>
    /// <param name="directory">The artifact directory, created here and passed to the child.</param>
    /// <param name="removedEnvironment">The inherited environment variables the child must not see.</param>
    /// <param name="captureHang">Records a timed-out child's state from its process id and the artifact directory; best effort, it must not throw.</param>
    /// <param name="addedEnvironment">The environment variables the child is given; none when null.</param>
    /// <returns>The child's exit code.</returns>
    internal static async Task<int> RunAsync(ITestOutputHelper output, string scenario, string directory, IReadOnlyList<string> removedEnvironment, Func<int, string, Task> captureHang, IReadOnlyDictionary<string, string>? addedEnvironment = null) =>
        (await RunChildAsync(output, scenario, directory, removedEnvironment, captureHang, addedEnvironment).ConfigureAwait(false)).ExitCode;

    /// <summary>Reads a test process's redirected pipe to its end as UTF-8 text.</summary>
    /// <param name="pipe">The redirected standard output or standard error of an <see cref="ITestProcess"/>.</param>
    /// <returns>The text the process wrote.</returns>
    internal static Task<string> ReadTextAsync(Stream pipe) => ReadTextAsync(pipe, failure: null);

    /// <summary>Reads a test process's redirected pipe to its end as UTF-8 text, completing <paramref name="failure"/> once
    /// a fixture child's failure report arrives on it.</summary>
    /// <param name="pipe">The redirected standard output or standard error of an <see cref="ITestProcess"/>.</param>
    /// <param name="failure">Completed when the pipe carries a fixture child's failure report; none when null.</param>
    /// <returns>The text the process wrote.</returns>
    internal static async Task<string> ReadTextAsync(Stream pipe, TaskCompletionSource? failure)
    {
        byte[] report = Encoding.UTF8.GetBytes(FailurePrefix);
        using var text = new MemoryStream();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = await pipe.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
        {
            // A report split across two reads is found from the end of the text before this read.
            int from = (int)Math.Max(0, text.Length - report.Length + 1);
            await text.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
            if (failure is not null && text.GetBuffer().AsSpan(from, (int)text.Length - from).IndexOf(report) >= 0)
            {
                _ = failure.TrySetResult();
            }
        }

        return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
    }

    /// <summary>
    /// Runs a hang-capture tool against a timed-out child, within its bound; it is stopped when it outlives it. Best effort:
    /// it never throws, and a failure is written to <paramref name="statusPath"/>.
    /// </summary>
    /// <param name="tool">The capture tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="timeout">How long it may run.</param>
    /// <param name="name">What the status note calls it.</param>
    /// <param name="statusPath">Where a failure is written.</param>
    /// <returns>The capture.</returns>
    internal static async Task RunCaptureToolAsync(string tool, IReadOnlyList<string> arguments, TimeSpan timeout, string name, string statusPath)
    {
        string? failure = null;
        try
        {
            TimeProvider clock = ServiceLookup.Get<TimeProvider>();
            using ITestProcess capture = TestProcess.Start(new TestProcessStart(tool, arguments, [], RedirectInput: false, RedirectOutput: true, RedirectError: true));
            Task<string> captureOutput = ReadTextAsync(capture.StandardOutput);
            Task<string> captureError = ReadTextAsync(capture.StandardError);
            try
            {
                _ = await capture.WaitForExitAsync(timeout, clock).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                failure = $"{name} did not finish within {timeout.TotalSeconds} s and was stopped.";
            }
            finally
            {
                if (!capture.HasExited)
                {
                    capture.Kill(entireTree: true);
                    _ = await capture.WaitForExitAsync(CleanupTimeout, clock).ConfigureAwait(false);
                }

                _ = await Task.WhenAll(captureOutput, captureError).WaitAsync(CleanupTimeout, clock).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            // The tool's start, its bounded wait and its output each fail only in these ways; anything else is a fixture bug.
            failure = $"{name} failed: {exception.Message}";
        }

        if (failure is null)
        {
            return;
        }

        try
        {
            await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(statusPath, Encoding.UTF8.GetBytes(failure), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The status note is diagnostic only; the timeout failure and fixture cleanup proceed without it.
        }
    }

    /// <summary>
    /// Runs a repository tool to its end within its bound on the lookup's clock, writing <paramref name="input"/> to its
    /// standard input, and keeps what it wrote. A tool that outlives its bound is stopped and the timeout is thrown.
    /// </summary>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="input">Its whole standard input.</param>
    /// <param name="timeout">How long it may run.</param>
    /// <returns>Its exit code, standard output and standard error.</returns>
    internal static async Task<ToolRun> RunToolAsync(string tool, IReadOnlyList<string> arguments, string input, TimeSpan timeout)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using ITestProcess run = TestProcess.Start(new TestProcessStart(tool, arguments, ["BASH_ENV"], RedirectInput: true, RedirectOutput: true, RedirectError: true));
        Task<string> output = ReadTextAsync(run.StandardOutput, null);
        Task<string> error = ReadTextAsync(run.StandardError, null);
        try
        {
            await run.StandardInput.WriteAsync(Encoding.UTF8.GetBytes(input)).ConfigureAwait(false);
            await run.StandardInput.DisposeAsync().ConfigureAwait(false);
            int exit = await run.WaitForExitAsync(timeout, clock).ConfigureAwait(false);
            return new ToolRun(exit, await output.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false), await error.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false));
        }
        finally
        {
            if (!run.HasExited)
            {
                run.Kill(entireTree: true);
                _ = await run.WaitForExitAsync(CleanupTimeout, clock).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Gets a fixture child's home (<see cref="TestLookup.BeginForProcess(Unfaked, string)"/>) from its arguments: a folder
    /// named for its scenario in its output folder, so the browser's cache and chromium.log stay with the fixture's evidence
    /// and no two scenarios that share an output folder share a browser cache.
    /// </summary>
    /// <param name="args">The child's arguments: the scenario name and its output folder.</param>
    /// <returns>The scenario's home; null when the arguments are not a scenario and its output folder.</returns>
    internal static string? Home(string[] args) => args is [var scenario, var output] ? Path.Combine(output, scenario) : null;

    /// <summary>
    /// Marks the start of the fixture child on its layer, the origin of its stage markers' elapsed time, at the start of
    /// the child's Main.
    /// </summary>
    /// <param name="layer">The fixture child's process-wide layer.</param>
    internal static void Begin(TestLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        _ = layer.Use(new FixtureStart(ServiceLookup.Get<TimeProvider>().GetTimestamp()));
    }

    /// <summary>Writes a fixture progress marker so a timed-out child shows the last stage it reached.</summary>
    /// <param name="stage">The stage reached.</param>
    internal static void Stage(string stage) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Fixture stage at {ServiceLookup.Get<TimeProvider>().GetElapsedTime(ServiceLookup.Get<FixtureStart>().Timestamp).TotalSeconds:F2} s: {stage}"));

    /// <summary>Starts the scenario in a child, waits for it within the fixture bound and keeps its output.</summary>
    /// <returns>The child's exit code and its standard error.</returns>
    private static async Task<ChildExit> RunChildAsync(ITestOutputHelper output, string scenario, string directory, IReadOnlyList<string> removedEnvironment, Func<int, string, Task> captureHang, IReadOnlyDictionary<string, string>? addedEnvironment)
    {
        string executable = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "Denice.CrossPlatform.Tests");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        using ITestProcess process = TestProcess.Start(new TestProcessStart(executable, [scenario, directory], removedEnvironment, RedirectInput: false, RedirectOutput: true, RedirectError: true)
        {
            AddedEnvironment = addedEnvironment ?? new Dictionary<string, string>(StringComparer.Ordinal),
        });
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> stdout = ReadTextAsync(process.StandardOutput, failure);
        Task<string> stderr = ReadTextAsync(process.StandardError);
        int exitCode;
        string error;
        try
        {
            exitCode = await WaitForExitAsync(process, failure.Task).ConfigureAwait(false);
        }
        catch (TimeoutException timeout)
        {
            Exception? cleanupFailure = await CaptureAndStopAsync(process, directory, captureHang).ConfigureAwait(false);
            if (cleanupFailure is not null)
            {
                throw new AggregateException("The native fixture timed out and could not be stopped.", timeout, cleanupFailure);
            }

            throw;
        }
        finally
        {
            string log;
            try
            {
                TimeProvider clock = ServiceLookup.Get<TimeProvider>();
                string standardOutput = await stdout.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false);
                error = await stderr.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false);
                log = standardOutput + "\n" + error;
            }
            catch (TimeoutException)
            {
                log = "The native fixture's output did not close after it was stopped.";
                error = log;
            }

            await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(Path.Combine(directory, "execution.log"), Encoding.UTF8.GetBytes(log), CancellationToken.None).ConfigureAwait(false);
            output.WriteLine(log);
        }

        return new ChildExit(exitCode, error);
    }

    /// <summary>
    /// Waits for the child within the fixture bound, and once it reported its failure, within
    /// <see cref="ShutdownAfterFailureTimeout"/> of that report.
    /// </summary>
    /// <param name="process">The child.</param>
    /// <param name="failure">Completes when the child reports its failure.</param>
    /// <returns>The child's exit code.</returns>
    /// <exception cref="TimeoutException">The child outlived the fixture bound, or its shutdown after its failure outlived its bound.</exception>
    private static async Task<int> WaitForExitAsync(ITestProcess process, Task failure)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        Task<int> exit = process.WaitForExitAsync(FixtureTimeout, clock);
        if (await Task.WhenAny(exit, failure).ConfigureAwait(false) == exit)
        {
            return await exit.ConfigureAwait(false);
        }

        if (await Task.WhenAny(exit, Task.Delay(ShutdownAfterFailureTimeout, clock)).ConfigureAwait(false) == exit)
        {
            return await exit.ConfigureAwait(false);
        }

        throw new TimeoutException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The fixture child reported its failure, and its shutdown after it did not end within {ShutdownAfterFailureTimeout.TotalSeconds} s, so it was stopped."));
    }

    /// <summary>Writes the error a fixture child's Main ended with to the child's log and to its standard error.</summary>
    /// <param name="error">The managed exception.</param>
    /// <returns>Always true: every managed exception that ends the child is reported, then exits it with <see cref="FailedExitCode"/>.</returns>
    private static bool Report(Exception error)
    {
        IConsole console = ServiceLookup.Get<IConsole>();
        console.WriteLine(FailurePrefix + error.Message);
        console.ErrorWriteLine(error.ToString());
        return true;
    }

    /// <summary>Captures a timed-out fixture's state, then always stops it, whatever happened to the best-effort capture.</summary>
    /// <returns>The failure to stop the fixture, or null when it exited.</returns>
    private static async Task<Exception?> CaptureAndStopAsync(ITestProcess process, string directory, Func<int, string, Task> captureHang)
    {
        Exception? stopFailure = null;
        try
        {
            await captureHang(process.Id, directory).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                process.Kill(entireTree: true);
                _ = await process.WaitForExitAsync(CleanupTimeout, ServiceLookup.Get<TimeProvider>()).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                stopFailure = exception;
            }
        }

        return stopFailure;
    }

    /// <summary>When the fixture child started, on the clock's timestamp base.</summary>
    /// <param name="Timestamp">The timestamp.</param>
    internal sealed record FixtureStart(long Timestamp);

    /// <summary>How a fixture child ended.</summary>
    /// <param name="ExitCode">The child's exit code.</param>
    /// <param name="Error">What the child wrote to standard error.</param>
    private sealed record ChildExit(int ExitCode, string Error);

    /// <summary>A repository tool's run (<see cref="RunToolAsync"/>).</summary>
    /// <param name="ExitCode">The tool's exit code.</param>
    /// <param name="Output">What it wrote to standard output.</param>
    /// <param name="Error">What it wrote to standard error.</param>
    internal sealed record ToolRun(int ExitCode, string Output, string Error);
}
