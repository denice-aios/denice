// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        using RedirectedStream first = streams.Create(1, streams.Constant);
        using RedirectedStream second = streams.Create(2, streams.Constant);
        first.Join();
        second.Join();
        mixer.QueueSpeech(Block(Frames, 0.125f));
        buffers.Render(mixer);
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        for (int index = 0; index < 2000; index++)
        {
            buffers.Render(mixer);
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        using RedirectedStream mono = streams.Create(1, streams.EveryChannel);
        mono.Format = new OutputUnitFormat(48000, 0x29, 1, 32);
        mono.Converter = StreamRateConverter.Create(mono);
        using RedirectedStream failed = streams.Create(2, streams.Failing);
        using RedirectedStream unconnected = streams.Create(3, null);
        mono.Join();
        failed.Join();
        unconnected.Join();

        buffers.Render(mixer);

        Assert.Equal(3, mixer.RegisteredSources);
        Assert.Equal(1, mixer.Cycles);
        Assert.Equal(Frames, mixer.LastCycleFrames);
        Assert.Equal(0.25f, buffers.Left[10], 6);
        Assert.Equal(0.25f, buffers.Right[10], 6);
    }

    [Fact]
    public void Speech_HeldThenClearedThroughTheMixer_KeepsTheUtteranceCounters()
    {
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        int ticks = 0;
        mixer.MainThreadTick = () => ticks++;
        Assert.NotNull(mixer.MainThreadTick);
        mixer.QueueSpeech(Block(100, 0.1f));
        mixer.HoldSpeech(true);
        buffers.Render(mixer);
        Assert.Equal(0, mixer.SpeechFramesMixed);
        Assert.Equal(0f, buffers.Left[0]);

        mixer.HoldSpeech(false);
        buffers.Render(mixer);
        Assert.Equal(100, mixer.SpeechFramesMixed);
        Assert.Equal(0.1f, buffers.Left[0], 6);
        Assert.Equal(0f, buffers.Left[150]);

        mixer.QueueSpeech(Block(1000, 0.2f));
        buffers.Render(mixer);
        Assert.Equal(100 + Frames, mixer.SpeechFramesDone);

        // Clearing counts the rest of the block being mixed as done at the next cycle, without mixing it.
        mixer.ClearSpeech();
        buffers.Render(mixer);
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        using RedirectedStream stream = streams.Create(1, streams.Constant);
        stream.Join();
        for (int index = 0; index < 400; index++)
        {
            buffers.Render(mixer);
        }

        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        Assert.Equal(["25 mixed audio blocks were dropped because the main thread fell behind."], log.Errors);
        Assert.Equal(375, log.Packets.Count);
    }

    [Fact]
    public void Unregister_WithNoCallbackRunning_ReturnsAtOnce()
    {
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var buffers = new RenderBuffers(Frames);
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        using RedirectedStream stream = streams.Create(1, streams.Constant);
        stream.Join();
        buffers.Render(mixer);
        stream.Leave();
        Assert.Equal(StreamState.Unregistered, stream.State);
        Assert.False(stream.InCallback);
    }

    [Fact]
    public void AStream_LeavesTheMixerInItsOwnDispose()
    {
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        RedirectedStream stream = streams.Create(1, streams.Constant);
        try
        {
            stream.Join();
            stream.Join();
            Assert.Equal(1, mixer.RegisteredSources);
            Assert.Equal(StreamState.Registered, stream.State);
        }
        finally
        {
            stream.Dispose();
        }

        Assert.Equal(0, mixer.RegisteredSources);
        Assert.Equal(StreamState.Disposed, stream.State);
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin(ObservedClock.Create(time, pauses.Writer));
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        await using BlockedRender blocked = BlockedRender.Start(streams, mixer, null);
        Task unregister = DedicatedThread.Run(() => blocked.Stream.Leave());

        // The removal's first pause on the clock comes after it reads its start time.
        await NextPause(pauses.Reader, unregister).ConfigureAwait(true);
        time.Advance(TimeSpan.FromMilliseconds(callbackMilliseconds));

        // The next pause comes after its elapsed-time check, with the callback still inside Chromium.
        await NextPause(pauses.Reader, unregister).ConfigureAwait(true);
        streams.Release.Set();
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
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin(ObservedClock.Create(new FakeTimeProvider(), pauses.Writer));
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        using RedirectedStream counted = streams.Create(2, streams.Counting);
        await using BlockedRender blocked = BlockedRender.Start(streams, mixer, counted);
        counted.Leave();
        Assert.False(pauses.Reader.TryRead(out _), "Removing an idle stream must not wait for another stream's callback.");
        streams.Release.Set();
        await blocked.Render.ConfigureAwait(true);
        Assert.Equal(0, streams.CountingCalls);
    }

    [Fact]
    public void CoreAudioCycle_PlacesOnTheOutputsSampleCounter_SoOnlyARealSkipPlacesACycleAgain_AndRecordsAtHostTime()
    {
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        var mixer = new MixerCore();
        _ = layer.Use<IMixer>(mixer);
        float[] left = new float[Frames];
        float[] right = new float[Frames];
        const long Jump = 3164;
        static long Host(long frame) => 1_000_000_000L + (frame * 1_000_000_000L / IMixer.SampleRate);
        var hosts = new List<long>();
        void Cycle(long hostFrame, long sample)
        {
            RenderBuffers.Render(mixer, left, right, Host(hostFrame), sample);
            hosts.Add(Host(hostFrame));
        }

        // Speech keeps every cycle in the recording, so each recorded block's time can be read back.
        mixer.QueueSpeech(Block(Frames * 16, 0.125f));

        // Consecutive sample times whose host stamps jump 3164 frames ahead from the third cycle on: the output played every
        // frame in order, so every cycle follows the one before it and only the host jump is reported.
        for (int cycle = 0; cycle < 6; cycle++)
        {
            long sample = cycle * Frames;
            Cycle(sample + (cycle >= 2 ? Jump : 0), sample);
        }

        Assert.Equal(0, mixer.Reanchors);
        Assert.Equal(Jump, mixer.LargestHostJump);
        Assert.Equal(0, mixer.LargestPlacementGap);

        // The output's own sample counter skips 3164 frames: a real skip, so the cycle is placed again and the gap reported.
        long skipped = (6 * Frames) + Jump;
        Cycle(skipped + Jump, skipped);
        Assert.Equal(1, mixer.Reanchors);
        Assert.Equal(Jump, mixer.LargestPlacementGap);

        // A cycle with no valid sample time is placed at its host time, as every cycle was before.
        new RenderBuffers(Frames).Render(mixer);
        Assert.Equal(2, mixer.Reanchors);

        // The recording keeps each cycle's host time, jump included: the sample counter only places the warm-up.
        var log = new SinkLog();
        mixer.DrainTo(LoggingSink.Create(log));
        double nanosecondsPerTick = ServiceLookup.Get<ICoreMedia>().HostTimeToNanoseconds(1_000_000_000) / 1e9;
        long[] expected = [.. hosts.Select(host => ServiceLookup.Get<ICoreMedia>().HostTimeToNanoseconds((ulong)(host / nanosecondsPerTick)) / 1_000_000)];
        Assert.Equal(expected, log.PacketTimes.Take(expected.Length));
    }

    [Fact]
    public void TheMacMixerOutputRendersTheRedirectionsCoreAudioCycle()
    {
        // The output and every redirected stream share the registered cycle, so each stream's callback receives the
        // AudioTimeStamp of the cycle the output is rendering.
        using var streams = new FakeStreams();
        using TestLayer layer = streams.Begin();
        using FakeMixerOutput output = SilentCoreAudioOutput();
        using var mixer = new BrowserMixer();
        _ = layer.Shared(_ => new MixerCore()).Shared(_ => new AudioOutputRedirection()).Use<IMixerOutput>(output).Use(mixer);

        mixer.Start(InstantWaitClock.Create());

        Assert.True(ServiceLookup.Get<MixerCore>().Cycles > 0);
        Assert.NotNull(ServiceLookup.Get<CoreAudioCycle>().Time);
        Assert.Equal(ServiceLookup.Get<AudioOutputRedirection>().TrackedUnits, new MacAudioRedirection().OpenStreams);
    }

    private static async Task NextPause(ChannelReader<TimeSpan> pauses, Task unregister)
    {
        // The removal waits in one-millisecond pauses on the injected clock; returning instead means it stopped waiting.
        Task<TimeSpan> pause = pauses.ReadAsync().AsTask();
        Assert.True(await Task.WhenAny(pause, unregister).ConfigureAwait(true) == pause, "Removal must not return while the stream's callback still runs.");
    }

    private static float[] Block(int length, float value) => Enumerable.Repeat(value, length).ToArray();

    /// <summary>
    /// Fake Chromium streams for one test, each pulled through a managed render function, with the events a blocking
    /// stream's callback signals and the calls a counting one received.
    /// </summary>
    private sealed class FakeStreams : IDisposable
    {
        private readonly FakeChromiumStreams _chromium = new();
        private int _countingCalls;

        internal FakeStreams()
        {
            Blocking = (time, buffers, channels, frames) =>
            {
                Entered.Set();
                Release.Wait();
                return 0;
            };
            Counting = (time, buffers, channels, frames) =>
            {
                _ = Interlocked.Increment(ref _countingCalls);
                return 0;
            };
        }

        internal ManualResetEventSlim Entered { get; } = new(false);

        internal ManualResetEventSlim Release { get; } = new(true);

        internal RenderFunction Constant { get; } = (time, buffers, channels, frames) =>
        {
            // 0.25 on the first channel, 0.5 on the second.
            buffers.Channel(0)[..frames].Fill(0.25f);
            buffers.Channel(1)[..frames].Fill(0.5f);
            return 0;
        };

        internal RenderFunction Blocking { get; }

        internal RenderFunction EveryChannel { get; } = (time, buffers, channels, frames) =>
        {
            for (int channel = 0; channel < channels; channel++)
            {
                buffers.Channel(channel)[..frames].Fill(0.25f);
            }

            return 0;
        };

        internal RenderFunction Failing { get; } = (time, buffers, channels, frames) =>
        {
            // Chromium reports a failed render; whatever it left in the buffers must not reach the mix.
            buffers.Channel(0)[..frames].Fill(0.9f);
            buffers.Channel(1)[..frames].Fill(0.9f);
            return -1;
        };

        internal RenderFunction Counting { get; }

        internal int CountingCalls => Volatile.Read(ref _countingCalls);

        public void Dispose()
        {
            Entered.Dispose();
            Release.Dispose();
        }

        /// <summary>Begins the test's layer: the streams' own Core Audio cycle and render functions, and the mixer's clock if given.</summary>
        internal TestLayer Begin(TimeProvider? clock = null)
        {
            TestLayer layer = BeginCoreAudio(_chromium);
            return clock is null ? layer : layer.Use(clock);
        }

        internal RedirectedStream Create(nint unit, RenderFunction? render)
        {
            var stream = new RedirectedStream(new AudioUnitReference(unit));
            _chromium.Connect(stream, render);
            stream.Format = new OutputUnitFormat(48000, 0x29, 2, 32);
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

        internal FakeStreams? Streams { get; private init; }

        public async ValueTask DisposeAsync()
        {
            Streams!.Release.Set();
            await Render.ConfigureAwait(true);
            Stream.Dispose();
        }

        /// <summary>Starts one render cycle that blocks inside a new stream's Chromium callback.</summary>
        /// <param name="streams">The test's fake streams, on whose layer the mixer waits on the test's clock.</param>
        /// <param name="mixer">The mixer to render.</param>
        /// <param name="after">A second stream registered after the blocking one, or null.</param>
        /// <returns>The blocked render, which owns the blocking stream.</returns>
        internal static BlockedRender Start(FakeStreams streams, MixerCore mixer, RedirectedStream? after)
        {
            RedirectedStream? stream = streams.Create(1, streams.Blocking);
            try
            {
                stream.Join();
                after?.Join();

                streams.Entered.Reset();
                streams.Release.Reset();
                var buffers = new RenderBuffers(Frames);
                Task render = DedicatedThread.Run(() => buffers.Render(mixer));
                streams.Entered.Wait();

                // Ownership of the stream passes to the blocked render.
                var blocked = new BlockedRender(stream, render) { Streams = streams };
                stream = null;
                return blocked;
            }
            finally
            {
                if (stream is not null)
                {
                    // The start failed: the held callback is released here, since no blocked render owns it.
                    streams.Release.Set();
                    stream.Dispose();
                }
            }
        }
    }
}
