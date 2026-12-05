// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The frames thread on every OS: it renders the first frame before returning from its start and keeps rendering every
/// 60 Hz slot while the main thread is busy (as while the browser starts); the recording's work runs on it, waited for or
/// not; its failures reach the main thread; each frame's GPU work is inside the window's GPU scope; and it stops on request.
/// </summary>
public sealed class FrameThreadTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly PacingClock _clock = new();
    private readonly FakeDesktopHost _host = new();
    private readonly DesktopFrames _frames;
    private readonly IFrameRunner _thread;

    public FrameThreadTests()
    {
        // The frames thread paces itself with 1 ms delays: on the pacing clock each passes at once, so its slots fly by.
        var startup = StartupTimeline.Create(_clock, _clock.GetTimestamp(), _ => { });
        _frames = DesktopFrames.Create(_host.Window, RecordingPipeline.Create(), FrameStatistics.Create(), startup, _clock, BootShow.Create(_host.PlaySound, startup));
        _thread = FrameThread.Create(_frames, _clock);
    }

    public void Dispose()
    {
        _thread.Dispose();
        _frames.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void FramesKeepRenderingWhileTheMainThreadIsBusy()
    {
        _thread.StartFrames(encoders: null);
        _thread.TakeRendered().Should().BeTrue("the first frame is rendered before the start returns");
        _host.Window.Presented.Should().NotBeEmpty();

        // The main thread is busy and does not tick, as while the browser starts.
        SpinWait.SpinUntil(_thread.TakeRendered, Patience).Should().BeTrue("the frames thread renders on its own");

        _thread.StopRendering();
        int presented = _host.Window.Presented.Count;
        presented.Should().BeGreaterThan(1);
        _host.Window.OpenGpuScopes.Should().Be(0, "every frame's GPU work closes its scope");
        _thread.Invoke(() => { });
        _host.Window.Presented.Should().HaveCount(presented, "no frame is rendered after rendering stops");
        _thread.TakeRendered();
        _thread.TakeRendered().Should().BeFalse();
    }

    [Fact]
    public void WorkRunsOnTheFramesThreadAndItsFailureReachesTheMainThread()
    {
        Thread? framesThread = null;
        _thread.Invoke(() => framesThread = Thread.CurrentThread);
        framesThread.Should().NotBeNull().And.NotBeSameAs(Thread.CurrentThread, "invoked work runs on the frames thread");

        FluentActions.Invoking(() => _thread.Invoke(() => throw new InvalidOperationException("invoked")))
            .Should().Throw<InvalidOperationException>().WithMessage("invoked", "a waited call rethrows its failure to its caller");
        _thread.ThrowIfFailed();

        Thread? posted = null;
        _thread.Post(() => posted = Thread.CurrentThread);
        _thread.Post(() => throw new InvalidOperationException("posted"));
        _thread.Invoke(() => { });
        posted.Should().BeSameAs(framesThread, "posted work runs in order on the frames thread");
        FluentActions.Invoking(_thread.ThrowIfFailed).Should().Throw<InvalidOperationException>().WithMessage("posted");
    }

    [Fact]
    public void ARecordingThatCannotStartFailsTheStartOnTheMainThread()
    {
        FluentActions.Invoking(() => _thread.StartFrames(() => throw new RecordingException("refused")))
            .Should().Throw<RecordingException>().WithMessage("refused");
        _thread.TakeRendered().Should().BeFalse("nothing is rendered after a failed start");
    }

    [Fact]
    public void ADisposedThreadTakesNoMoreWork()
    {
        _thread.Dispose();

        FluentActions.Invoking(() => _thread.Invoke(() => { })).Should().Throw<ObjectDisposedException>();
    }
}
