// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

public sealed class BrowserAudioMixerTests
{
    private const int Frames = 256;

    [Fact]
    public void SpeechQueue_SpeakRightAfterCancelFinishesFromItsOwnStart()
    {
        // Regression: the cancelled block's unplayed tail must not count toward the next utterance's position.
        var speech = new SpeechQueue();
        speech.Enqueue(Block(1000, 0.1f));
        var left = new float[Frames];
        var right = new float[Frames];
        _ = speech.MixInto(left, right);
        speech.Clear();
        long start = speech.Queued;
        speech.Enqueue(Block(500, 0.2f));
        long finish = start + 500;
        Array.Clear(left);
        _ = speech.MixInto(left, right);
        Assert.Equal(0.2f, left[0]);
        for (int cycle = 0; cycle < 10 && speech.Done < finish; cycle++)
        {
            speech.MixInto(left, right);
        }

        Assert.True(speech.Done >= finish, $"Done {speech.Done} never reached {finish}.");
        Assert.Equal(Frames + 500, speech.Mixed);
        Assert.Equal(speech.Queued, speech.Done);
    }

    [Fact]
    public void SpeechQueue_ClearCountsQueuedBlocksAsDoneAtOnce()
    {
        var speech = new SpeechQueue();
        speech.Enqueue(Block(300, 0.1f));
        speech.Enqueue(Block(400, 0.1f));
        speech.Clear();
        Assert.Equal(700, speech.Done);
        Assert.Equal(0, speech.Mixed);
    }

    [Fact]
    public void SpeechQueue_HoldStopsAtABlockBoundaryAndResumes()
    {
        var speech = new SpeechQueue();
        speech.Enqueue(Block(100, 0.1f));
        speech.Enqueue(Block(100, 0.3f));
        speech.Hold(true);
        var left = new float[Frames];
        var right = new float[Frames];
        _ = speech.MixInto(left, right);
        Assert.Equal(0, speech.Mixed);
        speech.Hold(false);
        _ = speech.MixInto(left, right);
        Assert.Equal(200, speech.Mixed);
        Assert.Equal(0.3f, left[150], 6);
    }

    [Fact]
    public void Render_SumsStreamsAndSpeechAtUnityAndHandsTheSameBlockToTheSink()
    {
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        using RedirectedStream first = FakeStreams.Create(1, FakeStreams.Constant);
        using RedirectedStream second = FakeStreams.Create(2, FakeStreams.Constant);
        first.Join(mixer, cycle);
        second.Join(mixer, cycle);
        mixer.QueueSpeech(Block(Frames, 0.125f));
        buffers.Render(cycle, mixer);
        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));

        // Each fake stream writes 0.25 on its first channel and 0.5 on its second.
        Assert.Equal(0.625f, buffers.Left[10], 6);
        Assert.Equal(1.125f, buffers.Right[10], 6);
        Assert.Equal(new AudioFormat(2, 48000), log.Format);
        Assert.Equal(Frames, Assert.Single(log.Packets).Length);
        Assert.Equal(0.625f, log.Packets[0][10], 6);
        Assert.Empty(log.Errors);
    }

    [Fact]
    public void Render_WithNoStreamOrSpeech_QueuesNothingSoAStalledMainThreadDropsNothing()
    {
        // Regression: while CEF starts, the main thread cannot drain; silent cycles must not fill the queue and be reported as drops.
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        for (int index = 0; index < 2000; index++)
        {
            buffers.Render(cycle, mixer);
        }

        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        Assert.Empty(log.Packets);
        Assert.Empty(log.Errors);
        Assert.Null(mixer.Failure);
    }

    [Fact]
    public void DrainTo_ReportsTheFirstFailureOnce()
    {
        var mixer = new MixerCore();
        _ = mixer.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("first"));
        _ = mixer.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("second"));
        var log = new SinkLog();
        IPlatformBrowserAudioSink sink = LoggingSink.Create(log);
        mixer.DrainTo(sink);
        mixer.DrainTo(sink);
        Assert.Equal(["first"], log.Errors);
    }

    [Fact]
    public void Render_MixesAConvertedStreamAndLeavesOutAFailedOrUnconnectedOne()
    {
        // A mono stream goes through its converter (folded to both sides); a stream whose Chromium callback fails, and one
        // Chromium has not given a callback yet, add nothing to the mix.
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        using RedirectedStream mono = FakeStreams.Create(1, FakeStreams.EveryChannel);
        mono.Format = new RedirectedStream.StreamFormat(48000, 0x29, 1, 32);
        mono.Converter = StreamRateConverter.Create(mono);
        using RedirectedStream failed = FakeStreams.Create(2, FakeStreams.Failing);
        using RedirectedStream unconnected = FakeStreams.Create(3, null);
        mono.Join(mixer, cycle);
        failed.Join(mixer, cycle);
        unconnected.Join(mixer, cycle);

        buffers.Render(cycle, mixer);

        Assert.Equal(3, mixer.RegisteredSources);
        Assert.Equal(1, mixer.Cycles);
        Assert.Equal(Frames, mixer.LastCycleFrames);
        Assert.Equal(0.25f, buffers.Left[10], 6);
        Assert.Equal(0.25f, buffers.Right[10], 6);
    }

    [Fact]
    public void Speech_HeldThenClearedThroughTheMixer_KeepsTheUtteranceCounters()
    {
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        int ticks = 0;
        mixer.MainThreadTick = () => ticks++;
        Assert.NotNull(mixer.MainThreadTick);
        mixer.QueueSpeech(Block(100, 0.1f));
        mixer.HoldSpeech(true);
        buffers.Render(cycle, mixer);
        Assert.Equal(0, mixer.SpeechFramesMixed);
        Assert.Equal(0f, buffers.Left[0]);

        mixer.HoldSpeech(false);
        buffers.Render(cycle, mixer);
        Assert.Equal(100, mixer.SpeechFramesMixed);
        Assert.Equal(0.1f, buffers.Left[0], 6);
        Assert.Equal(0f, buffers.Left[150]);

        mixer.QueueSpeech(Block(1000, 0.2f));
        buffers.Render(cycle, mixer);
        Assert.Equal(100 + Frames, mixer.SpeechFramesDone);

        // Clearing counts the rest of the block being mixed as done at the next cycle, without mixing it.
        mixer.ClearSpeech();
        buffers.Render(cycle, mixer);
        Assert.Equal(1100, mixer.SpeechFramesQueued);
        Assert.Equal(mixer.SpeechFramesQueued, mixer.SpeechFramesDone);
        Assert.Equal(100 + Frames, mixer.SpeechFramesMixed);
        Assert.Equal(0f, buffers.Left[0]);

        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        Assert.Equal(2, log.Packets.Count);
        Assert.Equal(1, ticks);
    }

    [Fact]
    public void DrainTo_ReportsBlocksDroppedWhileTheMainThreadFellBehind()
    {
        // The mixed queue holds two seconds; 400 undrained cycles of 256 frames overflow it by 25 blocks.
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        using RedirectedStream stream = FakeStreams.Create(1, FakeStreams.Constant);
        stream.Join(mixer, cycle);
        for (int index = 0; index < 400; index++)
        {
            buffers.Render(cycle, mixer);
        }

        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        Assert.Equal(["25 mixed audio blocks were dropped because the main thread fell behind."], log.Errors);
        Assert.Equal(375, log.Packets.Count);
    }

    [Fact]
    public void Unregister_WithNoCallbackRunning_ReturnsAtOnce()
    {
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        using RedirectedStream stream = FakeStreams.Create(1, FakeStreams.Constant);
        stream.Join(mixer, cycle);
        buffers.Render(cycle, mixer);
        stream.Leave(mixer);
        Assert.Equal(StreamState.Unregistered, stream.State);
        Assert.False(stream.InCallback);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(2300, true)]
    public async Task Unregister_WaitsForTheStreamsOwnRunningCallbackWithoutTimeout(int callbackMilliseconds, bool reportsLongWait)
    {
        // There is no timeout. Chromium frees the callback's context once the stop returns, so returning early would be
        // unsafe. A callback running past two seconds is reported while the wait continues. Time is a fake clock moved
        // only while the removal waits on it, so the callback's length is exact on any host.
        var time = new FakeTimeProvider();
        var pauses = Channel.CreateUnbounded<TimeSpan>();
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        await using BlockedRender blocked = BlockedRender.Start(mixer, cycle, ObservedClock.Create(time, pauses.Writer), null);
        Task unregister = Task.Run(() => blocked.Stream.Leave(mixer));

        // The removal's first pause on the clock comes after it reads its start time.
        await NextPause(pauses.Reader, unregister).ConfigureAwait(true);
        time.Advance(TimeSpan.FromMilliseconds(callbackMilliseconds));

        // The next pause comes after its elapsed-time check, with the callback still inside Chromium.
        await NextPause(pauses.Reader, unregister).ConfigureAwait(true);
        FakeStreams.Release.Set();
        await blocked.Render.ConfigureAwait(true);
        time.Advance(TimeSpan.FromMilliseconds(1));
        await unregister.ConfigureAwait(true);
        Assert.False(blocked.Stream.InCallback);
        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        Assert.Equal(reportsLongWait, log.Errors.Any(error => error.Contains("more than two seconds", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Unregister_DoesNotWaitForAnotherStreamAndTheRunningCycleSkipsTheRemovedStream()
    {
        // Regression: a cycle that read its snapshot before the removal must not call the removed stream afterwards,
        // because Chromium frees that stream's callback context once its stop returns.
        var pauses = Channel.CreateUnbounded<TimeSpan>();
        var mixer = new MixerCore();
        var cycle = new CoreAudioCycle();
        using RedirectedStream counted = FakeStreams.Create(2, FakeStreams.Counting);
        FakeStreams.CountingCalls = 0;
        await using BlockedRender blocked = BlockedRender.Start(mixer, cycle, ObservedClock.Create(new FakeTimeProvider(), pauses.Writer), counted);
        counted.Leave(mixer);
        Assert.False(pauses.Reader.TryRead(out _), "Removing an idle stream must not wait for another stream's callback.");
        FakeStreams.Release.Set();
        await blocked.Render.ConfigureAwait(true);
        Assert.Equal(0, FakeStreams.CountingCalls);
    }

    [Fact]
    public void TheMacMixerOutputRendersTheRedirectionsCoreAudioCycle()
    {
        // The output and every redirected stream share the redirection's cycle, so each stream's callback receives the
        // AudioTimeStamp of the cycle the output is rendering.
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        CoreAudioCycle? rendered = null;
        using BrowserMixer mixer = redirection.CreateMixer(cycle =>
        {
            rendered = cycle;
            return SilentCoreAudioOutput(cycle);
        });

        mixer.Start(InstantWaitClock.Create());

        Assert.Same(redirection.Cycle, rendered);
        Assert.True(mixer.Core.Cycles > 0);
        Assert.NotNull(redirection.Cycle.Time);
        Assert.Equal(AudioOutputRedirection.TrackedUnits, redirection.OpenStreams);
    }

    [Fact]
    public void TheMacBrowserStartsClosed()
    {
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        using BrowserMixer mixer = redirection.CreateMixer();
        IPlatformBrowser redirected = MacChromiumHost.CreateBrowser(mixer, redirection);
        IPlatformBrowser unredirected = MacChromiumHost.CreateBrowser();

        redirected.Pump();
        unredirected.Shutdown();

        Assert.True(redirected.IsClosed);
        Assert.True(unredirected.IsClosed);
        Assert.False(redirected.IsReady);
        Assert.Throws<ArgumentNullException>(() => MacChromiumHost.CreateBrowser(null!, redirection));
    }

    private static async Task NextPause(ChannelReader<TimeSpan> pauses, Task unregister)
    {
        // The removal waits in one-millisecond pauses on the injected clock; returning instead means it stopped waiting.
        Task<TimeSpan> pause = pauses.ReadAsync().AsTask();
        Assert.True(await Task.WhenAny(pause, unregister).ConfigureAwait(true) == pause, "Removal must not return while the stream's callback still runs.");
    }

    private static float[] Block(int length, float value) => Enumerable.Repeat(value, length).ToArray();

    /// <summary>A render callback held inside a stream's Chromium callback.</summary>
    /// <param name="Stream">The stream being pulled.</param>
    /// <param name="Render">The render cycle, finishing once released.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BlockedRender(RedirectedStream Stream, Task Render);

    /// <summary>Fake Chromium streams, each pulled through a managed render source.</summary>
    private static class FakeStreams
    {
        internal static ManualResetEventSlim Entered { get; } = new(false);

        internal static ManualResetEventSlim Release { get; } = new(true);

        internal static RenderFunction Constant { get; } = (time, buffers, channels, frames) =>
        {
            // 0.25 on the first channel, 0.5 on the second.
            buffers.Channel(0).AsSpan(0, frames).Fill(0.25f);
            buffers.Channel(1).AsSpan(0, frames).Fill(0.5f);
            return 0;
        };

        internal static RenderFunction Blocking { get; } = (time, buffers, channels, frames) =>
        {
            Entered.Set();
            _ = Release.Wait(TimeSpan.FromSeconds(10));
            return 0;
        };

        internal static RenderFunction EveryChannel { get; } = (time, buffers, channels, frames) =>
        {
            for (int channel = 0; channel < channels; channel++)
            {
                buffers.Channel(channel).AsSpan(0, frames).Fill(0.25f);
            }

            return 0;
        };

        internal static RenderFunction Failing { get; } = (time, buffers, channels, frames) =>
        {
            // Chromium reports a failed render; whatever it left in the buffers must not reach the mix.
            buffers.Channel(0).AsSpan(0, frames).Fill(0.9f);
            buffers.Channel(1).AsSpan(0, frames).Fill(0.9f);
            return -1;
        };

        internal static RenderFunction Counting { get; } = (time, buffers, channels, frames) =>
        {
            CountingCalls++;
            return 0;
        };

        internal static int CountingCalls { get; set; }

        internal static RedirectedStream Create(nint unit, RenderFunction? render)
        {
            RedirectedStream stream = RedirectedStream.Create(unit);
            stream.Source = render is null ? null : new RenderSource(render);
            stream.Format = new RedirectedStream.StreamFormat(48000, 0x29, 2, 32);
            return stream;
        }
    }

    /// <summary>
    /// One render cycle held inside a stream's Chromium callback until the test releases it. It owns that stream; disposing
    /// it releases the callback and waits for the cycle before the stream is disposed.
    /// </summary>
    private sealed class BlockedRender : IAsyncDisposable
    {
        private BlockedRender(RedirectedStream stream, Task render)
        {
            Stream = stream;
            Render = render;
        }

        /// <summary>Gets the stream whose callback blocks.</summary>
        internal RedirectedStream Stream { get; }

        /// <summary>Gets the render cycle, finishing once released.</summary>
        internal Task Render { get; }

        public async ValueTask DisposeAsync()
        {
            FakeStreams.Release.Set();
            await Render.ConfigureAwait(true);
            Stream.Dispose();
        }

        /// <summary>Starts one render cycle that blocks inside a new stream's Chromium callback.</summary>
        /// <param name="mixer">The mixer to render.</param>
        /// <param name="cycle">The Core Audio cycle the streams read.</param>
        /// <param name="clock">The mixer's clock.</param>
        /// <param name="after">A second stream registered after the blocking one, or null.</param>
        /// <returns>The blocked render, which owns the blocking stream.</returns>
        internal static BlockedRender Start(MixerCore mixer, CoreAudioCycle cycle, TimeProvider clock, RedirectedStream? after)
        {
            mixer.UseClock(clock);
            RedirectedStream? stream = FakeStreams.Create(1, FakeStreams.Blocking);
            try
            {
                stream.Join(mixer, cycle);
                after?.Join(mixer, cycle);

                FakeStreams.Entered.Reset();
                FakeStreams.Release.Reset();
                var buffers = new RenderBuffers(Frames);
                Task render = Task.Run(() => buffers.Render(cycle, mixer));
                Assert.True(FakeStreams.Entered.Wait(TimeSpan.FromSeconds(5)));

                // Ownership of the stream passes to the blocked render.
                var blocked = new BlockedRender(stream, render);
                stream = null;
                return blocked;
            }
            finally
            {
                stream?.Dispose();
            }
        }
    }
}
