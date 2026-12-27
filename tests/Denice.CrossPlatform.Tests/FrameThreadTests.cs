// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Threading.Channels;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The frames thread on every OS: it renders the first frame before returning from its start and keeps rendering every
/// 60 Hz slot while the main thread is busy (as while the browser starts); the recording's work runs on it, waited for or
/// not; its failures reach the main thread; it binds the window's draw context for as long as it runs; it keeps drawing
/// and recording every slot while an import is slow or the screen blocks; it raises itself to the OS's display level, and
/// work and its close wake its wait; and it stops on request.
/// </summary>
public sealed class FrameThreadTests : IDisposable
{
    private const nint PageTexture = 0x1000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // The frames thread paces itself with 1 ms delays: on the pacing clock each passes at once, so its slots fly by.
    private readonly PacingClock _clock = new();

    public void Dispose() => _clock.Dispose();

    [Fact]
    public void FramesKeepRenderingWhileTheMainThreadIsBusy()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        thread.StartFrames(encoders: null);
        int first = Drawn(host.Window);
        first.Should().BePositive("the first frame is rendered before the start returns");

        // The main thread is busy and does not tick, as while the browser starts.
        SpinWait.SpinUntil(() => Drawn(host.Window) > first, Patience).Should().BeTrue("the frames thread renders on its own");

        thread.StopRendering();
        int presented = Drawn(host.Window);
        thread.Invoke(() => { });
        Drawn(host.Window).Should().Be(presented, "no frame is rendered after rendering stops");
        host.Window.Drawing.Should().BeTrue("the draw context stays bound to the frames thread while it is open");
        thread.Close();
        host.Window.Drawing.Should().BeFalse("the frames thread releases the draw context when it ends");
        host.Window.LockedCalls.Should().BeEmpty("no window call is made under the frames' lock");
    }

    [Fact]
    public void TheFramesThreadKeepsDrawingEverySlotWhileAnImportOnTheMainThreadIsSlow()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        thread.StartFrames(encoders: null);

        // The import's GPU copy is slow: it returns only after the frames thread has drawn thirty more frames, which it
        // could not if it waited for the import or its lock were held across the copy.
        int drawnWhileImporting = 0;
        host.Window.DuringImport = () =>
        {
            int before = Drawn(host.Window);
            SpinWait.SpinUntil(() => Drawn(host.Window) >= before + 30, Patience).Should().BeTrue("the frames thread keeps drawing while the import copies");
            drawnWhileImporting = Drawn(host.Window) - before;
        };
        frames.Import(BrowserLayer.Page, new FakeFrame(PageTexture), CefColorType.Bgra8888, 64, 64, SKRect.Create(64, 64));

        drawnWhileImporting.Should().BeGreaterThanOrEqualTo(30);
        SpinWait.SpinUntil(() => host.Window.Presented.Any(frame => frame.PageSource is not null), Patience).Should().BeTrue("the finished picture is drawn");
        thread.Close();
        host.Window.LockedCalls.Should().BeEmpty("no window call is made under the frames' lock");
    }

    [Fact]
    public void AnImportFinishesWhileThePresentOnTheFramesThreadIsBlocked()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        thread.StartFrames(encoders: null);

        // The next present blocks, as on a stalled screen, until the main thread's import has finished.
        using var imported = new ManualResetEventSlim();
        using var blocked = new ManualResetEventSlim();
        host.Window.DuringPresent = () =>
        {
            if (!blocked.IsSet)
            {
                blocked.Set();
                SpinWait.SpinUntil(() => imported.IsSet, Patience).Should().BeTrue("the import does not wait for the frames thread");
            }
        };
        SpinWait.SpinUntil(() => blocked.IsSet, Patience).Should().BeTrue();
        frames.Import(BrowserLayer.Page, new FakeFrame(PageTexture), CefColorType.Bgra8888, 64, 64, SKRect.Create(64, 64));
        imported.Set();

        frames.HasPage.Should().BeTrue("the import finished while the present was blocked");
        thread.Close();
        host.Window.LockedCalls.Should().BeEmpty("no window call is made under the frames' lock");
    }

    [Fact]
    public void WorkRunsOnTheFramesThreadAndItsFailureReachesTheMainThread()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        Thread? framesThread = null;
        thread.Invoke(() => framesThread = Thread.CurrentThread);
        framesThread.Should().NotBeNull().And.NotBeSameAs(Thread.CurrentThread, "invoked work runs on the frames thread");

        FluentActions.Invoking(() => thread.Invoke(() => throw new InvalidOperationException("invoked")))
            .Should().Throw<InvalidOperationException>().WithMessage("invoked", "a waited call rethrows its failure to its caller");
        thread.ThrowIfFailed();

        Thread? posted = null;
        thread.Post(() => posted = Thread.CurrentThread);
        thread.Post(() => throw new InvalidOperationException("posted"));
        thread.Invoke(() => { });
        posted.Should().BeSameAs(framesThread, "posted work runs in order on the frames thread");
        FluentActions.Invoking(thread.ThrowIfFailed).Should().Throw<InvalidOperationException>().WithMessage("posted");
    }

    [Fact]
    public async Task WorkSetForEveryPassRunsBeforeThePassesPostedWork_AndItsFailureReachesTheMainThread()
    {
        // A clock that moves only when the test steps it: each pass of the frames thread ends in its 1 ms wait, a timer the
        // clock reports, so the test knows when a pass has ended and starts the next one itself.
        var time = new FakeTimeProvider(PacingClock.RunStart);
        var timers = Channel.CreateUnbounded<TimeSpan>();
        using var host = FakeDesktopHost.Begin(ObservedClock.Create(time, timers.Writer));
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        try
        {
            _ = await timers.Reader.ReadAsync();

            // Both are given between passes, so the next pass runs both: the work set for every pass first.
            var ran = new ConcurrentQueue<string>();
            thread.Every(() => ran.Enqueue("every"));
            thread.Post(() => ran.Enqueue("posted"));
            ran.Should().BeEmpty("no pass runs until the clock is stepped");
            await NextPass(time, timers.Reader);
            ran.Should().Equal("every", "posted");
            await NextPass(time, timers.Reader);
            ran.Should().Equal(["every", "posted", "every"], "it runs again on the next pass, with no work posted");

            thread.Every(() => throw new InvalidOperationException("every"));
            await NextPass(time, timers.Reader);
            FluentActions.Invoking(thread.ThrowIfFailed).Should().Throw<InvalidOperationException>().WithMessage("every");
        }
        finally
        {
            // The thread ends at its next pass once closing, so the clock is stepped until it has, also after a failure.
            Task closing = Task.Run(thread.Close);
            while (!closing.IsCompleted)
            {
                time.Advance(TimeSpan.FromMilliseconds(1));
                _ = await Task.WhenAny(closing, timers.Reader.ReadAsync().AsTask());
            }

            await closing;
        }
    }

    [Fact]
    public void PostedWorkThatHoldsBackAFrameIsReportedAsPostedWork()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        FrameStatistics statistics = FrameStatistics.Create();
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), statistics, BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        thread.StartFrames(encoders: null);

        // Work on the frames thread runs for 400 ms between two frames, as the recording's work could.
        thread.Invoke(() => _clock.Advance(TimeSpan.FromMilliseconds(400)));
        int presented = Drawn(host.Window);
        SpinWait.SpinUntil(() => Drawn(host.Window) > presented, Patience).Should().BeTrue("the frames thread renders after the work");
        thread.StopRendering();

        statistics.Describe(null).Should().MatchRegex(
            @"then posted work \+ waiting for the next frame\): [0-9.]+-[0-9.]+ s 4[0-9]{2} ms = [0-9]+ \+ [0-9]+ (to|off) screen \+ [0-9]+ \+ 400 \+ [0-9]+[;.]",
            "the longest interval is the one the work held back, and the work is its time");
        thread.Close();
    }

    [Fact]
    public void ARecordingThatCannotStartFailsTheStartOnTheMainThread()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        FluentActions.Invoking(() => thread.StartFrames(() => throw new RecordingException("refused")))
            .Should().Throw<RecordingException>().WithMessage("refused");
        thread.Invoke(() => { });
        Drawn(host.Window).Should().Be(0, "nothing is rendered after a failed start");
    }

    [Fact]
    public void TheFramesThreadRaisesItselfToTheOsDisplayLevelAndSaysSo()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        Thread? framesThread = null;
        thread.Invoke(() => framesThread = Thread.CurrentThread);
        thread.Close();

        framesThread.Should().NotBeNull();
        host.Priority.Threads.Should().Equal([framesThread!], "the frames thread raises itself once, before its first frame");
        host.Console.Output.Should().Contain("frames thread scheduling: " + RecordedThreadPriority.Raised);
    }

    [Fact]
    public void WorkAndCloseWakeTheFramesThreadsWait()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.ThreadWait.UntilWoken = true;
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);

        // Every wait lasts until it is woken: only the work handed to the thread, and its close, end one.
        int ran = 0;
        thread.Post(() => Interlocked.Increment(ref ran));
        SpinWait.SpinUntil(() => Volatile.Read(ref ran) == 1, Patience).Should().BeTrue("posted work wakes the thread");
        thread.Post(() => Interlocked.Increment(ref ran));
        SpinWait.SpinUntil(() => Volatile.Read(ref ran) == 2, Patience).Should().BeTrue("each piece of work wakes it again");
        thread.Invoke(() => Interlocked.Increment(ref ran));
        ran.Should().Be(3, "invoked work wakes the thread and is waited for");

        Task closed = Task.Run(thread.Close);
        SpinWait.SpinUntil(() => closed.IsCompleted, Patience).Should().BeTrue("closing wakes the thread so it can end");
    }

    [Fact]
    public void ADisposedThreadTakesNoMoreWork()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        DesktopFrames frames = host.CreateFrames(RecordingPipeline.Create(), FrameStatistics.Create(), BootShow.Create());
        using var thread = new FrameThread();
        thread.Open(frames);
        thread.Dispose();

        FluentActions.Invoking(() => thread.Invoke(() => { })).Should().Throw<ObjectDisposedException>();
    }

    private static int Drawn(FakeDesktopWindow window)
    {
        lock (window.Presented)
        {
            return window.Presented.Count;
        }
    }

    // Steps the clock past the frames thread's wait and waits for the pass it starts to end in its next wait.
    private static async Task NextPass(FakeTimeProvider time, ChannelReader<TimeSpan> timers)
    {
        time.Advance(TimeSpan.FromMilliseconds(1));
        _ = await timers.ReadAsync().ConfigureAwait(false);
    }
}
