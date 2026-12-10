// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>Runs one named native fixture scenario in a bounded child of this test assembly's own executable, so the
/// scenario executes on that child's OS main thread. The child's output is kept as <c>execution.log</c>; a child that
/// outlives its bound is handed to the platform's hang capture and then killed. It is a real-time fixture: the caller's
/// layer falls through to production, whose real clock bounds the child.</summary>
internal static class FixtureChildProcess
{
    /// <summary>The bound for stopping a child and draining its output.</summary>
    internal static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan FixtureTimeout = TimeSpan.FromSeconds(90);

    /// <summary>Starts the scenario in a child of this assembly's executable and waits for it within the fixture bound.</summary>
    /// <param name="output">The test log that also receives the child's output.</param>
    /// <param name="scenario">The scenario name the child's Main dispatches.</param>
    /// <param name="directory">The artifact directory, created here and passed to the child.</param>
    /// <param name="removedEnvironment">The inherited environment variables the child must not see.</param>
    /// <param name="captureHang">Records a timed-out child's state from its process id and the artifact directory; best effort, it must not throw.</param>
    /// <param name="addedEnvironment">The environment variables the child is given; none when null.</param>
    /// <returns>The child's exit code.</returns>
    internal static async Task<int> RunAsync(ITestOutputHelper output, string scenario, string directory, IReadOnlyList<string> removedEnvironment, Func<int, string, Task> captureHang, IReadOnlyDictionary<string, string>? addedEnvironment = null)
    {
        string executable = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "Denice.CrossPlatform.Tests");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        using ITestProcess process = TestProcess.Start(new TestProcessStart(executable, [scenario, directory], removedEnvironment, RedirectInput: false, RedirectOutput: true, RedirectError: true)
        {
            AddedEnvironment = addedEnvironment ?? new Dictionary<string, string>(StringComparer.Ordinal),
        });
        Task<string> stdout = ReadTextAsync(process.StandardOutput);
        Task<string> stderr = ReadTextAsync(process.StandardError);
        int exitCode;
        try
        {
            exitCode = await process.WaitForExitAsync(FixtureTimeout, ServiceLookup.Get<TimeProvider>()).ConfigureAwait(false);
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
                log = await stdout.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false) + "\n" + await stderr.WaitAsync(CleanupTimeout, clock).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                log = "The native fixture's output did not close after it was stopped.";
            }

            await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(Path.Combine(directory, "execution.log"), Encoding.UTF8.GetBytes(log), CancellationToken.None).ConfigureAwait(false);
            output.WriteLine(log);
        }

        return exitCode;
    }

    /// <summary>Reads a test process's redirected pipe to its end as UTF-8 text.</summary>
    /// <param name="pipe">The redirected standard output or standard error of an <see cref="ITestProcess"/>.</param>
    /// <returns>The text the process wrote.</returns>
    internal static async Task<string> ReadTextAsync(Stream pipe)
    {
        using var text = new MemoryStream();
        await pipe.CopyToAsync(text).ConfigureAwait(false);
        return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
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
}
