// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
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
    private readonly IApplicationSession _session = FixedApplicationSession.Create(StartupPage);

    public void Dispose() => _clock.Dispose();

    [Fact]
    public void AnEndRequestEndsTheRunOnItsNextTickAndFinishesTheRecording()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        IRunControl control = ServiceLookup.Get<IRunControl>();
        int pumps = 0;
        host.Window.OnPump = _ =>
        {
            if (++pumps == 20)
            {
                control.RequestEnd();
            }
        };

        int exit = Run(host, "out.mp4");

        exit.Should().Be(0);
        host.Window.Pumps.Should().Be(21, "the loop ends on the tick that saw the request, and pumps once more while the browser closes");
        host.Window.IsOpen.Should().BeTrue("the run ended from code, not because its window closed");
        host.Events.Should().ContainInOrder("browser close", "encoder finish", "browser shutdown", "window close");
        host.Encoder.Calls.Should().Contain("end video");
        host.Desktop.LastRecordingError.Should().BeNull();
    }

    [Fact]
    public void ARunThatIsNeverAskedToEndRunsUntilItsWindowCloses()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        long started = _clock.GetTimestamp();
        host.Window.OpenWhen = () => _clock.GetElapsedTime(started) < TimeSpan.FromMilliseconds(50);

        int exit = Run(host, recordingPath: null);

        exit.Should().Be(0);
        ServiceLookup.Get<IRunControl>().EndRequested.Should().BeFalse();
        host.Window.Pumps.Should().BeGreaterThan(1);
    }

    [Fact]
    public void AnEndRequestIsIdempotent()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Shared<IRunControl>(_ => new RunControl());
        IRunControl control = ServiceLookup.Get<IRunControl>();
        control.RequestEnd();
        control.RequestEnd();

        control.EndRequested.Should().BeTrue();
    }

    private int Run(FakeDesktopHost host, string? recordingPath) =>
        host.Desktop.RunAndShutDown(desktop => desktop.Run(_session, QuietStartup.Create(_clock), recordingPath, durationSeconds: null, ServiceLookup.Get<IRunControl>(), _clock, "cache", 0, TimeSpan.FromSeconds(10), webEngineGpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess, recordingSize: null));
}
