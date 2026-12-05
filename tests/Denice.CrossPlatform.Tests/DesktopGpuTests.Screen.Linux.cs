// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Engine;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen's first slice on the Linux GPU (<see cref="ScreenSlice"/>): None, Diagnostics pressed into Golden Right,
/// pressed again back to None, recorded to hardware-fixture-output/screen-linux.mp4.
/// </summary>
public sealed partial class DesktopGpuTests
{
    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight()
    {
        // The desktop's CEF runs on the main application thread, so the scenario runs in a bounded child of this executable.
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, ScreenSlice.Scenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    /// <summary>The Diagnostics display driven by the core (<see cref="DiagnosticsSlice"/>), recorded to hardware-fixture-output/diagnostics-linux.mp4.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    [Trait(TestStability.Trait, TestStability.Unstable)]
    [Trait(TestStability.CauseTrait, CefXFreeAllocatorMismatch)]
    [Trait(TestStability.SignatureTrait, CefXFreeAbort)]
    public async Task TheCoreOpensDiagnosticsAndShowsTheOsAndCpuCardsWithTheRunner()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, DiagnosticsSlice.Scenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(services, processId, artifacts));
        Assert.Equal(0, exitCode);
    }

    private static void AssertScreen(ISystemServices services, string output) => RecordScreen(services, output, "screen", ScreenSlice.RunSeconds, ScreenSlice.Run);

    private static void AssertDiagnostics(ISystemServices services, string output) => RecordScreen(services, output, "diagnostics", DiagnosticsSlice.RunSeconds, (clock, stage, run, statistics) => DiagnosticsSlice.Run(clock, services.Random.NewGuid().ToString("N"), stage, run, statistics));

    /// <summary>Records a screen slice to hardware-fixture-output/{name}-linux.mp4.</summary>
    private static void RecordScreen(ISystemServices services, string output, string name, double seconds, Func<TimeProvider, Action<string>, Func<IApplicationSession, IStartupTimeline, int>, Func<string>, BootSeen> slice)
    {
        string recording = Path.Combine(output, name + "-linux.mp4");
        string cache = Path.Combine(output, name + "-cache");
        using var speakers = new FakeMixerOutput();
        using BrowserMixer mixer = BrowserMixer.Create((_, _) => speakers);
        IPlatformDesktop desktop = DesktopRun.Create(LinuxDesktopHost.Create(services.Environment.GetBaseDirectory(), mixer));
        BootSeen seen = slice(services.Clock, text => FixtureChildProcess.Stage(services, text), (application, startup) => desktop.Run(application, startup, recording, seconds, RunControl.Create(), services.Clock, cache, ScreenSlice.DebugPort, TimeSpan.FromSeconds(10)), () => desktop.LastFrameStatistics);
        ScreenSlice.AssertRecorded(services, recording, desktop.LastRecordingError, desktop.LastFrameStatistics, seen, new LinuxRecordingDecoder(services.FileSystem.GetFileReader(), services.Clock));
    }
}
