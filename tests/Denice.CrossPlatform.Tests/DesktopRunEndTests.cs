// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Ending a desktop run from code (<see cref="IRunControl"/>), as a diagnostics script's end does: the frame loop sees the
/// request on its next tick and leaves through the run's normal stop, so the browser closes and the recording finishes
/// exactly as when the window closes.
/// </summary>
public sealed class DesktopRunEndTests : IDisposable
{
    private static readonly Uri StartupPage = new("data:text/html,startup");
    private readonly PacingClock _clock = new();
    private readonly FakeDesktopHost _host = new();
    private readonly IPlatformDesktop _desktop;
    private readonly IApplicationSession _session = FixedApplicationSession.Create(StartupPage);
    private readonly IRunControl _control = RunControl.Create();

    public DesktopRunEndTests()
    {
        _desktop = DesktopRun.Create(_host, InlineFrameRunner.Create);
        _host.Script.ClosesAfterPumps = 1;
    }

    public void Dispose()
    {
        _host.Encoder.Release();
        _clock.Dispose();
    }

    [Fact]
    public void AnEndRequestEndsTheRunOnItsNextTickAndFinishesTheRecording()
    {
        int pumps = 0;
        _host.Window.OnPump = _ =>
        {
            if (++pumps == 20)
            {
                _control.RequestEnd();
            }
        };

        int exit = Run("out.mp4");

        exit.Should().Be(0);
        _host.Window.Pumps.Should().Be(21, "the loop ends on the tick that saw the request, and pumps once more while the browser closes");
        _host.Window.IsOpen.Should().BeTrue("the run ended from code, not because its window closed");
        _host.Events.Should().ContainInOrder("browser close", "browser shutdown", "window dispose");
        _host.Encoder.Calls.Should().Contain("end video");
        _desktop.LastRecordingError.Should().BeNull();
    }

    [Fact]
    public void ARunThatIsNeverAskedToEndRunsUntilItsWindowCloses()
    {
        long started = _clock.GetTimestamp();
        _host.Window.OpenWhen = () => _clock.GetElapsedTime(started) < TimeSpan.FromMilliseconds(50);

        int exit = Run(recordingPath: null);

        exit.Should().Be(0);
        _control.EndRequested.Should().BeFalse();
        _host.Window.Pumps.Should().BeGreaterThan(1);
    }

    [Fact]
    public void AnEndRequestIsIdempotent()
    {
        _control.RequestEnd();
        _control.RequestEnd();

        _control.EndRequested.Should().BeTrue();
    }

    private int Run(string? recordingPath) =>
        _desktop.Run(_session, QuietStartup.Create(_clock), recordingPath, durationSeconds: null, _control, _clock, "cache", 0, TimeSpan.FromSeconds(10));
}
