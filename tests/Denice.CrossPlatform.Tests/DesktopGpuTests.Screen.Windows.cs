// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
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
    /// <summary>Runs the screen in a bounded child of this executable, whose main thread CEF runs on.</summary>
    /// <returns>The fixture run.</returns>
    [Fact]
    [Trait("Category", "GpuHardware")]
    public async Task TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight()
    {
        ISystemServices services = SystemServicesBuilder.Real().Build();
        string directory = Path.Combine(services.Environment.GetBaseDirectory(), "hardware-fixture-output");
        int exitCode = await FixtureChildProcess.RunAsync(services, _output, ScreenSlice.Scenario, directory, [], static (_, _) => Task.CompletedTask);
        Assert.Equal(0, exitCode);
    }

    private static void AssertScreen(ISystemServices services, string output)
    {
        string recording = Path.Combine(output, "screen-windows.mp4");
        string cache = Path.Combine(output, "screen-cache");
        using var speakers = new FakeMixerOutput();
        using BrowserMixer mixer = BrowserMixer.Create((_, _) => speakers);
        IPlatformDesktop desktop = DesktopRun.Create(WindowsDesktopHost.Create(new BrowserGpuCopyTermination(services.Environment), mixer));
        BootSeen seen = ScreenSlice.Run(services.Clock, text => FixtureChildProcess.Stage(services, text), (application, startup) => desktop.Run(application, startup, recording, ScreenSlice.RunSeconds, services.Clock, cache, ScreenSlice.DebugPort, TimeSpan.FromSeconds(10)), () => desktop.LastFrameStatistics);
        ScreenSlice.AssertRecorded(services, recording, desktop.LastRecordingError, desktop.LastFrameStatistics, seen, WindowsRecordingDecoder.Shared);
    }
}
