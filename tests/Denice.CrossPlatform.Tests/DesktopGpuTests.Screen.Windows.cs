// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Engine;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen's first slice on the Windows GPU (<see cref="ScreenSlice"/>): None, Diagnostics pressed into Golden Right,
/// pressed again back to None, recorded to hardware-fixture-output/screen-windows.mp4. The browser's audio goes to a mixer
/// whose output pulls it like a device without reaching one: the screen plays nothing.
/// </summary>
public sealed partial class DesktopGpuTests
{
    private static readonly TimeSpan HangDumpTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Runs the screen in a bounded child of this executable, whose main thread CEF runs on.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public async Task TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight()
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        await FixtureChildProcess.RunToSuccessAsync(_output, ScreenSlice.Scenario, directory, [], CaptureHangDumpAsync);
    }

    /// <summary>The Diagnostics display driven by the core (<see cref="DiagnosticsSlice"/>), recorded to hardware-fixture-output/diagnostics-windows.mp4.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public async Task TheCoreOpensDiagnosticsAndShowsTheOsAndCpuCardsWithTheRunner()
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        await FixtureChildProcess.RunToSuccessAsync(_output, DiagnosticsSlice.Scenario, directory, [], CaptureHangDumpAsync);
    }

    /// <summary>
    /// Writes a minidump of the timed-out child (every thread's stack, native and managed) to hang-&lt;process id&gt;.dmp in
    /// its artifact folder, which the screen fixtures share, before it is killed, with the runtime's createdump beside this
    /// self-contained test executable. Best effort: it never throws, and a failure is written to
    /// hang-&lt;process id&gt;-status.txt.
    /// </summary>
    private static Task CaptureHangDumpAsync(int processId, string directory)
    {
        string name = "hang-" + processId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return FixtureChildProcess.RunCaptureToolAsync(
            Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "createdump.exe"),
            ["--normal", "--name", Path.Combine(directory, name + ".dmp"), processId.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            HangDumpTimeout,
            "createdump",
            Path.Combine(directory, name + "-status.txt"));
    }

    private static void AssertScreen(TestLayer t, string output) => RecordScreen(t, output, "screen", ScreenSlice.RunSeconds, ScreenSlice.Run);

    private static void AssertDiagnostics(TestLayer t, string output) => RecordScreen(t, output, "diagnostics", DiagnosticsSlice.RunSeconds, (clock, stage, run, statistics) => DiagnosticsSlice.Run(clock, ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"), stage, run, statistics));

    /// <summary>Records a screen slice to hardware-fixture-output/{name}-windows.mp4.</summary>
    private static void RecordScreen(TestLayer t, string output, string name, double seconds, Func<TimeProvider, Action<string>, Func<IApplicationSession, IStartupTimeline, int>, Func<string>, BootSeen> slice)
    {
        string recording = Path.Combine(output, name + "-windows.mp4");

        // The fixture child measures real time on the real clock; the browser's audio goes to the fixture's mixer output.
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using var speakers = new FakeMixerOutput();
        _ = t.Use<IMixerOutput>(speakers).Settings(ScreenSlice.Settings).Settings(s => s.Run(recording, seconds));
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        BootSeen seen = slice(clock, FixtureChildProcess.Stage, (application, startup) => desktop.RunAndShutDown(run => run.Run(application, startup)), () => desktop.LastFrameStatistics);
        FixtureChildProcess.Stage("checking the recording");
        ScreenSlice.AssertRecordedInSync(recording, desktop.LastRecordingError, desktop.LastFrameStatistics, seen, new WindowsRecordingDecoder());
        FixtureChildProcess.Stage("recording checked");
    }
}
