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
    public void TheDesktopRequiresItsBaseDirectoryAndMixer()
    {
        string baseDirectory = SystemServicesBuilder.Real().Build().Environment.GetBaseDirectory();
        Assert.Throws<ArgumentNullException>(() => LinuxDesktop.Create(null!));
        Assert.Throws<ArgumentException>(() => LinuxDesktop.Create(string.Empty));
        Assert.Throws<ArgumentNullException>(() => LinuxDesktop.Create(baseDirectory, null!));
    }

    [Fact]
    public void BrowserAudio_WithNoRecorder_IsPlayedOnlyAndAFailureIsReportedWithoutARecordingFailure()
    {
        IPlatformDesktop desktop = LinuxDesktop.Create(SystemServicesBuilder.Real().Build().Environment.GetBaseDirectory());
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
