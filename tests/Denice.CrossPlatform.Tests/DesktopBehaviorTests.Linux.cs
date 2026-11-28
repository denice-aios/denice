// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>Linux desktop behavior that needs no display or graphics device, run on every Linux test leg.</summary>
public sealed class DesktopBehaviorTests
{
    [Fact]
    public void RecordingIsRefusedBeforeAnyNativeDesktopStarts_AndTheRunStartsWithNoAudioFailure()
    {
        TimeProvider clock = SystemServicesBuilder.Real().Build().Clock;
        IPlatformDesktop desktop = LinuxDesktop.Create();
        ((IPlatformBrowserAudioSink)desktop).OnAudioError("A failure from an earlier run.");

        int exit = desktop.Run(FixedApplicationSession.Create(new Uri("http://127.0.0.1/")), "capture.mp4", 1, clock, "cache", 0, TimeSpan.FromSeconds(10));

        Assert.Equal(1, exit);
        Assert.Equal(LinuxDesktop.UnconnectedRecording, desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.Contains("Browser audio: no failures.", desktop.LastFrameStatistics, StringComparison.Ordinal);
    }

    [Fact]
    public void BrowserAudio_WithNoRecorder_IsPlayedOnlyAndAFailureIsReportedWithoutARecordingFailure()
    {
        IPlatformDesktop desktop = LinuxDesktop.Create();
        var sink = (IPlatformBrowserAudioSink)desktop;

        // The mixer's drained audio reaches the desktop on every run; with no recorder attached it is not recorded.
        sink.OnAudioStarted(2, 48_000);
        sink.OnAudioPacket(0, 240, 5);
        sink.OnAudioStopped();
        sink.OnAudioError("The output device was lost.");

        Assert.Equal("The output device was lost.", desktop.LastAudioError);
        Assert.Null(desktop.LastRecordingError);
        Assert.Contains("Browser audio: FAILED: The output device was lost.", desktop.LastFrameStatistics, StringComparison.Ordinal);
    }
}
