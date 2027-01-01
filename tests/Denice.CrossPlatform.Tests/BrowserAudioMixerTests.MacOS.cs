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
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;
using static Denice.CrossPlatform.Tests.MixerHarness;
using static Denice.CrossPlatform.Tests.MixerWarmUpTests;

namespace Denice.CrossPlatform.Tests;

public sealed class BrowserAudioMixerTests(ITestOutputHelper testOutput)
{
    private const int Frames = 256;

    // A model of the osx-x64 runner's output in run 52800350332, not a measured device: its losses logged 278- and 279-frame
    // cycles (cycle-frames=278, 279), which a 256-frame buffer at 44.1 kHz converted to the mixer's 48 kHz gives; and host
    // stamps that moved from the sample sequence by up to 371 frames (host-jump=371).
    private const int ModelDeviceRate = 44_100;
    private const int ModelDeviceBuffer = 256;
    private const long HostJitterFrames = 371;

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

    /// <summary>
    /// The warm-up of #335 through the macOS Core Audio cycle, cycle by cycle in 278- and 279-frame cycles as the osx-x64
    /// runner's output delivered them. Host stamps that move by hundreds of frames from a continuous sample counter keep the
    /// lead and the hit exact, because only the output unit's own sample counter places a cycle (the positive control). A
    /// forward jump of that counter while the lead is heard is a real skip, since those frames were never played: the lead is
    /// lost as misaligned by exactly the jump, which is what both Intel runs logged (desktop: misaligned-by=2608; recovery:
    /// misaligned-by=880, sample-jump=880); the hit is withheld, the attempt does not commit, and nothing of the lead or the
    /// hit is heard after the skip. The same jumps before the lead is heard are absorbed while the page's lead still arrives
    /// ahead of its due frame, and lose it as missing once it does not. What the start does after a loss is not decided
    /// here: the coordinator's state after it is written to the test output, not asserted beyond this attempt.
    /// </summary>
    /// <param name="jump">How many frames the output's sample counter jumps, zero for none.</param>
    /// <param name="jumpAt">The heard frame from which the cycle that jumps starts, at the first whole cycle at or after it.</param>
    /// <param name="expected">The name of the lead's status at the end.</param>
    [Theory]
    [InlineData(0, 0L, "Proven")]
    [InlineData(880, HeardFrom + 48_000, "Misaligned")]
    [InlineData(2608, HeardFrom + 48_000, "Misaligned")]
    [InlineData(880, 24_000L, "Proven")]
    [InlineData(2608, 24_000L, "Missing")]
    public void TheIntelRunnersCoreAudioCycles_LoseTheLeadOnlyForAJumpInTheOutputsSampleCounter_AndNeverPlayAFalseHit(int jump, long jumpAt, string expected)
    {
        using TestLayer layer = IntelCycleLayer();
        long deviceCycles = 0;
        var run = new WarmUpRun(layer)
        {
            CycleFrames = _ => ModelCycleFrames(deviceCycles++),

            // The cycle's sample time is its first heard frame, so frames the output skipped are a gap in both. The host stamp
            // runs 0, 371 or 742 frames after it, changing every 279 frames from the second cycle on; it is never before the
            // sample time, so it is never before the first cycle's stamp.
            Output = (mixer, left, right, frame) =>
                RenderBuffers.Render(mixer, left, right, MixerClock.Nanoseconds(frame + (((frame / 279) % 3) * HostJitterFrames)), frame),
        };
        _ = run.PageStream(startFrame: HeardFrom - 2_000);

        // The speech queue runs to 1,920 frames past the hit's end; the last whole cycle ends at most 279 frames past this.
        long end = HitAt + Hit.Frames + Cycle;
        long skippedAt = jumpAt;
        if (jump > 0)
        {
            skippedAt = run.RenderThrough(jumpAt).Length;
            run.SkipFrames(jump);
        }

        float[] mixed = run.RenderThrough(end);
        long resumed = skippedAt + jump;
        testOutput.WriteLine(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"jump={jump} skipped-at={skippedAt} lead={run.Lead.Status} received={run.Lead.Received} misaligned-by={run.Lead.MisalignedBy} cycle-frames={run.Lead.MisalignedCycleFrames} reanchors={run.Reanchors} placement-gap={run.LargestPlacementGap} host-jump={run.LargestHostJump} cue={run.Cue.State} committed={run.Coordinator.IsCommitted} lost={run.Coordinator.IsLost} attempt={run.Coordinator.Attempt} waiting=\"{run.Coordinator.WaitingFor}\""));

        run.Lead.Status.ToString().Should().Be(expected);
        run.LargestHostJump.Should().BeGreaterThanOrEqualTo(HostJitterFrames, "the host stamps did move from the sample sequence");
        run.LargestPlacementGap.Should().Be(jump, "only the sample counter's own jump moves the placement");
        run.Reanchors.Should().Be(jump > 0 ? 1 : 0);
        if (string.Equals(expected, "Proven", StringComparison.Ordinal))
        {
            HeardTheLeadThenTheHit(run, mixed);
            return;
        }

        run.Cue.State.Should().Be(CueHit.HitState.Cancelled, "a lost lead never releases the hit");
        run.Coordinator.IsCommitted.Should().BeFalse("no THUMP from an attempt whose evidence was lost");
        run.Coordinator.IsLost.Should().BeTrue("the lead's loss is this attempt's loss");
        if (string.Equals(expected, "Misaligned", StringComparison.Ordinal))
        {
            run.Lead.MisalignedBy.Should().Be(jump, "the lead is lost by exactly the frames the output skipped");
            run.Lead.MisalignedCycleFrames.Should().BeOneOf(278, 279);
            HeardTheLeadUpTo(mixed, skippedAt);
        }

        mixed.Skip((int)Math.Max(resumed, HeardFrom)).Should().AllBeEquivalentTo(Speech, "after the loss nothing of the lead or the hit is heard");
    }

    /// <summary>
    /// The recovery run's loss of #335 through the macOS Core Audio cycle model, then the retry through the same cycles. The
    /// run's log gave, at the lead's first arrival: the stream 12,901 frames before the lead is heard from (heard-from minus
    /// first-stream), its first sounding frame 7,531 before (heard-from minus first-frame), first-sound-exact=1,
    /// received=1716, reanchors=1, sample-jump=768, host-jump=68; and at the loss: received=12026, misaligned-by=880 in a
    /// 279-frame cycle, reanchors=2, sample-jump=880, host-jump=78; largest-drift=0 at both. The mixer counts a host jump as
    /// the change, from one cycle to the next, of the host stamp's distance from the sample sequence. What this simulates,
    /// and assumes: the 278- and 279-frame cycles of the theory above, the run starting 59 frames into one so the logged
    /// counts fall on cycle starts; a start-up skip of 768 frames at the first cycle from 2,000 frames, before the stream
    /// joins; both clocks skipping together, the host stamps on the sample sequence except in the first cycle after each
    /// skip, which they reach 68 and then 78 frames late; the stream joining at the logged frame and playing on in order
    /// whatever the output skips; the start's own lead arrival bound; the retry arming in the cycle after the loss, its
    /// lead heard that bound later, its fresh stream's lead as far ahead as the first's, and the first attempt's stream
    /// playing on. With the skip, the first attempt loses its lead, nothing of that lead or of its hit is heard after the
    /// skip, and the retry's fresh stream proves the whole next lead and plays its one hit; with none (the control), the
    /// first attempt's lead and hit are exact.
    /// </summary>
    /// <param name="skip">Whether both clocks skip 880 frames while the lead is heard.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRecoveryRunsSkipOfBothClocksInTheLead_EndsTheFirstAttemptUnheard_AndTheRetrysFreshStreamProvesTheWholeLeadWithOneHit(bool skip)
    {
        using TestLayer layer = IntelCycleLayer();
        var model = new RecoveryRun(layer);
        WarmUpRun run = model.Run;
        model.ToTheFirstArrival();
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Arriving);
        (HeardFrom - run.Lead.FirstStream).Should().Be(RecoveryRun.StreamJoinedAhead, "the stream reaches the mixer as far ahead as logged");
        (HeardFrom - run.Lead.FirstArrived).Should().Be(RecoveryRun.LeadAhead, "the lead's first sounding frame arrives as far ahead as logged");
        run.Lead.FirstSoundExact.Should().Be(1, "the stream's first sound is the lead's");
        run.Lead.Received.Should().Be(RecoveryRun.ReceivedAtArrival);
        model.CountersAre(reanchors: 1, sampleJump: RecoveryRun.StartSkip, hostJump: RecoveryRun.StartHostLate);
        long before = HeardFrom + RecoveryRun.ReceivedAtLoss - RecoveryRun.LossCycle - RecoveryRun.StreamAhead;
        if (!skip)
        {
            HeardTheLeadThenTheHit(run, run.RenderThrough(HitAt + Hit.Frames + Cycle));
            model.CountersAre(reanchors: 1, sampleJump: RecoveryRun.StartSkip, hostJump: RecoveryRun.StartHostLate);
            run.Coordinator.Attempt.Should().Be(1);
            return;
        }

        long skippedAt = model.SkipBoth(before, RecoveryRun.Skip, RecoveryRun.SkipHostLate);
        skippedAt.Should().Be(before, "the modelled cycles end where the logged counts put the skip");
        int rearmedAt = model.LoseTheFirstAttempt(skippedAt);
        testOutput.WriteLine(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"loss: skipped-at={skippedAt} received={run.Lead.Received} misaligned-by={run.Lead.MisalignedBy} cycle-frames={run.Lead.MisalignedCycleFrames} reanchors={run.Reanchors} sample-jump={run.LargestPlacementGap} host-jump={run.LargestHostJump} largest-drift={run.LargestDrift} rearmed-at={rearmedAt}"));
        model.RetryFrom(skippedAt, rearmedAt);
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

    [Fact]
    public void TheMacMixerOutputAcceptsTheFramesOfEachCallbackThatRendered_AndNoneOfAFailedOne()
    {
        // Core Audio's render callback, called as the output unit calls it: a callback that renders gives its frames back to
        // Core Audio, the output's accepted result; a callback whose render fails is recorded as the output's failure and
        // adds nothing, and the next callback that renders adds its frames again.
        var probe = new FailingCycleProbe();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail)
            .RecordsCallbackFailures()
            .Use<TimeProvider>(InstantWaitClock.Create())
            .Shared(_ => new CoreAudioCycle())
            .Use<ICoreMedia>(new CoreMedia())
            .Use<ICoreAudioProbe>(probe)
            .Shared(_ => new MixerCore())
            .Shared<IMixer>(l => l.Get<MixerCore>());
        using var output = new MacMixerOutput();
        IAudioRenderTarget callback = output;
        float[] left = new float[CoreAudioBufferFrames];
        float[] right = new float[CoreAudioBufferFrames];
        MixerCore mixer = ServiceLookup.Get<MixerCore>();

        callback.Render(default, left, right);
        output.AcceptedFrames.Should().Be(CoreAudioBufferFrames, "the callback rendered its frames");

        probe.Fails = true;
        callback.Render(default, left, right);
        output.AcceptedFrames.Should().Be(CoreAudioBufferFrames, "a failed render gives Core Audio no frames of the mixer's");
        mixer.OutputFailures.Should().Be(1, "the failed render is the output's failure");

        probe.Fails = false;
        callback.Render(default, left, right);
        output.AcceptedFrames.Should().Be(2 * CoreAudioBufferFrames, "the next callback that rendered adds its frames");
        mixer.OutputFailures.Should().Be(1);
    }

    private static async Task NextPause(ChannelReader<TimeSpan> pauses, Task unregister)
    {
        // The removal waits in one-millisecond pauses on the injected clock; returning instead means it stopped waiting.
        Task<TimeSpan> pause = pauses.ReadAsync().AsTask();
        Assert.True(await Task.WhenAny(pause, unregister).ConfigureAwait(true) == pause, "Removal must not return while the stream's callback still runs.");
    }

    private static float[] Block(int length, float value) => Enumerable.Repeat(value, length).ToArray();

    // The layer the Core Audio cycle runs in for the warm-up theories: the real host-time conversion and no device probe.
    private static TestLayer IntelCycleLayer() => TestLookup.Begin(Unfaked.Fail)
        .Use<TimeProvider>(InstantWaitClock.Create())
        .Shared(_ => new CoreAudioCycle())
        .Use<ICoreMedia>(new CoreMedia())
        .Use<ICoreAudioProbe>(new NoCoreAudioProbe());

    // A model cycle's frames, as a 256-frame buffer at 44.1 kHz would give them in the mixer's 48 kHz: 278 or 279.
    private static int ModelCycleFrames(long cycle) =>
        (int)((((cycle + 1) * ModelDeviceBuffer * IMixer.SampleRate) / ModelDeviceRate) - ((cycle * ModelDeviceBuffer * IMixer.SampleRate) / ModelDeviceRate));

    // The first attempt's lead, exact over speech from its first heard frame up to the skip.
    private static void HeardTheLeadUpTo(float[] mixed, long skippedAt)
    {
        float[] heard = Sound.LeadLeft[..(int)(skippedAt - HeardFrom)].ToArray().Select(value => value + Speech).ToArray();
        mixed.AsSpan((int)HeardFrom, heard.Length).SequenceEqual(heard).Should().BeTrue("the lead was exact up to the skip");
    }

    /// <summary>A Core Audio probe that sees each cycle and, while <see cref="Fails"/> is on, fails the cycle's render.</summary>
    private sealed class FailingCycleProbe : ICoreAudioProbe
    {
        internal bool Fails { get; set; }

        public void Note(string text)
        {
            // Nothing to note.
        }

        public void Count(string name, long amount)
        {
            // Nothing to count.
        }

        public void RecordCall(Handle stream, string name, string? detail)
        {
            // Nothing to record.
        }

        public void OwnHandle(Handle stream)
        {
            // Nothing to own.
        }

        public void OnCycle(long hostNanoseconds, int frames, IMixerRender render)
        {
            if (Fails)
            {
                throw new InvalidOperationException("The cycle's render failed.");
            }
        }

        public void OnPull(RedirectedStream stream, long cycle, ReadOnlySpan<float> first, ReadOnlySpan<float> second)
        {
            // Nothing to observe.
        }

        public void OnControl(string what, Handle unit, RedirectedStream? stream, IMixer? mixer)
        {
            // Nothing to observe.
        }

        public void Report(IMixer core)
        {
            // Nothing to report.
        }
    }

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

    /// <summary>
    /// The recovery run's warm-up in the Core Audio cycle model, with the numbers its log gave; a model, not the device: the
    /// theory that runs it says what it assumes.
    /// </summary>
    private sealed class RecoveryRun
    {
        /// <summary>The model's start-up skip, before the stream joins: sample-jump=768 at the first arrival.</summary>
        internal const int StartSkip = 768;

        /// <summary>How late the host stamp ran in the cycle after the start-up skip: host-jump=68 at the first arrival.</summary>
        internal const int StartHostLate = 68;

        /// <summary>The skip while the lead was heard: misaligned-by=880 and sample-jump=880 at the loss.</summary>
        internal const int Skip = 880;

        /// <summary>How late the host stamp ran in the cycle after that skip: host-jump=78 at the loss.</summary>
        internal const int SkipHostLate = 78;

        /// <summary>The loss cycle's frames: cycle-frames=279.</summary>
        internal const int LossCycle = 279;

        /// <summary>How far before the lead's first heard frame the stream reached the mixer: heard-from minus first-stream.</summary>
        internal const int StreamJoinedAhead = 12_901;

        /// <summary>The lead frames received where the first arrival was logged: received=1716.</summary>
        internal const int ReceivedAtArrival = 1_716;

        /// <summary>How far before the lead's first heard frame its first sounding frame arrived: heard-from minus first-frame.</summary>
        internal const int LeadAhead = 7_531;

        /// <summary>The lead frames received when the lead was lost, the loss cycle's included: received=12026.</summary>
        internal const int ReceivedAtLoss = 12_026;

        // The first cycle's frames: the run starts this far into a cycle, so the cycle before the skip ends where the logged
        // counts put the skip, and the loss cycle is a 279-frame one.
        private const int Phase = 59;

        // The output's start-up skip comes at the first whole cycle from this heard frame.
        private const long StartSkipFrom = 2_000;

        private readonly Dictionary<long, long> _hostLate = [];
        private long _cycles;

        internal RecoveryRun(TestLayer layer) =>
            Run = new WarmUpRun(layer, bound: StartupOwner.LeadArrivalBoundFrames)
            {
                CycleFrames = _ =>
                {
                    long cycle = _cycles++;
                    return cycle == 0 ? Phase : ModelCycleFrames(cycle - 1);
                },

                // The cycle's sample time is its first heard frame, so frames the output skipped are a gap in both; its host
                // stamp is that frame too, but late in the first cycle after a skip.
                Output = (mixer, left, right, frame) =>
                    RenderBuffers.Render(mixer, left, right, MixerClock.Nanoseconds(frame + _hostLate.GetValueOrDefault(frame)), frame),
            };

        /// <summary>Gets how far ahead of its heard frame every lead frame arrives: its first sounding frame arrives <see cref="LeadAhead"/> early.</summary>
        internal static int StreamAhead => LeadAhead + Math.Min(Sound.LeadLeft.IndexOfAnyExcept(0f), Sound.LeadRight.IndexOfAnyExcept(0f));

        internal WarmUpRun Run { get; }

        /// <summary>Renders to a frame, then skips both clocks: the output's sample counter by the frames, the host stamps with it.</summary>
        /// <param name="from">The heard frame the skip comes at, at the first whole cycle from it.</param>
        /// <param name="frames">The frames skipped.</param>
        /// <param name="hostLate">How late the host stamp runs in the first cycle after the skip.</param>
        /// <returns>The heard frame the skip came at.</returns>
        internal long SkipBoth(long from, int frames, int hostLate)
        {
            long skippedAt = Run.RenderThrough(from).Length;
            Run.SkipFrames(frames);
            _hostLate[skippedAt + frames] = hostLate;
            return skippedAt;
        }

        /// <summary>
        /// The warm-up to where the first arrival was logged: the start-up skip, the stream joining at the logged frame, then
        /// the cycles to the logged received count, each landing on a cycle start.
        /// </summary>
        internal void ToTheFirstArrival()
        {
            _ = SkipBoth(StartSkipFrom, StartSkip, StartHostLate);
            Run.RenderThrough(HeardFrom - StreamJoinedAhead).LongLength.Should().Be(HeardFrom - StreamJoinedAhead, "a model cycle starts where the stream joined");
            _ = Run.PageStream(startFrame: HeardFrom - StreamAhead);
            Run.RenderThrough(HeardFrom - StreamAhead + ReceivedAtArrival).LongLength.Should().Be(HeardFrom - StreamAhead + ReceivedAtArrival, "a model cycle starts where the arrival was logged");
        }

        /// <summary>Checks the mixer's counters as a failed start reports them.</summary>
        /// <param name="reanchors">The cycles placed again.</param>
        /// <param name="sampleJump">The largest skip of the output's sample counter.</param>
        /// <param name="hostJump">The largest move of the host stamps from the sample sequence.</param>
        internal void CountersAre(int reanchors, long sampleJump, long hostJump)
        {
            Run.Reanchors.Should().Be(reanchors);
            Run.LargestPlacementGap.Should().Be(sampleJump, "only the output's sample counter places a cycle");
            Run.LargestHostJump.Should().Be(hostJump, "the host stamps move with the sample counter, late only after a skip");
            Run.LargestDrift.Should().Be(0, "every cycle follows the one before it or is placed again");
        }

        /// <summary>Renders the loss cycle after the skip and checks the first attempt's loss as logged.</summary>
        /// <param name="skippedAt">The heard frame the skip came at.</param>
        /// <returns>The heard frame the loss cycle ended at, where the retry arms.</returns>
        internal int LoseTheFirstAttempt(long skippedAt)
        {
            int rearmedAt = Run.RenderThrough(skippedAt + Skip + 1).Length;
            Run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Misaligned);
            Run.Lead.Received.Should().Be(ReceivedAtLoss, "the loss cycle's frames were received before the lead was lost");
            Run.Lead.MisalignedBy.Should().Be(Skip, "the lead is lost by exactly the frames the output skipped");
            Run.Lead.MisalignedCycleFrames.Should().Be(LossCycle);
            CountersAre(reanchors: 2, sampleJump: Skip, hostJump: SkipHostLate);
            Run.Coordinator.IsLost.Should().BeTrue("the lead's loss is the first attempt's loss");
            Run.Coordinator.IsCommitted.Should().BeFalse("no THUMP from an attempt whose evidence was lost");
            Run.Cue.State.Should().Be(CueHit.HitState.Armed, "the first attempt's hit is not due yet when the retry replaces it");
            return rearmedAt;
        }

        /// <summary>
        /// Arms the retry and its fresh stream, renders to the end of its hit, and checks the whole mix after the skip: speech
        /// alone to the retry, then one successful attempt over it, with the first attempt's hit due inside that span.
        /// </summary>
        /// <param name="skippedAt">The heard frame the skip came at.</param>
        /// <param name="rearmedAt">The heard frame the retry arms at.</param>
        internal void RetryFrom(long skippedAt, int rearmedAt)
        {
            int nextHeardFrom = rearmedAt + StartupOwner.LeadArrivalBoundFrames;
            Attempt next = Run.Rearm(nextHeardFrom);
            _ = Run.PageStream(startFrame: nextHeardFrom - StreamAhead);
            float[] mixed = Run.RenderThrough(nextHeardFrom + Sound.CueFrame + Hit.Frames);

            next.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "the retry's fresh stream carries the next lead");
            next.Lead.Received.Should().Be(Sound.CueFrame, "every frame of the next lead came from that stream");
            next.Lead.FirstStream.Should().BeGreaterThanOrEqualTo(rearmedAt, "the stream that carried it joined after the retry armed");
            (nextHeardFrom - next.Lead.FirstArrived).Should().Be(LeadAhead);
            next.Cue.State.Should().Be(CueHit.HitState.Released);
            Run.Cue.State.Should().Be(CueHit.HitState.Armed, "the first attempt's hit never reached the mixer again");
            Run.Coordinator.IsCommitted.Should().BeTrue();
            Run.Coordinator.Attempt.Should().Be(2);
            HitAt.Should().BeInRange(rearmedAt, nextHeardFrom + Sound.CueFrame, "the first attempt's hit was due inside the span checked below");

            HeardTheLeadUpTo(mixed, skippedAt);
            mixed.AsSpan((int)skippedAt + Skip, rearmedAt - ((int)skippedAt + Skip)).ToArray().Should().AllBeEquivalentTo(Speech, "after the loss nothing of the first attempt is heard");
            float[] expected = OneAttemptOverSpeech(rearmedAt, nextHeardFrom);
            mixed.AsSpan(rearmedAt, expected.Length).SequenceEqual(expected).Should().BeTrue("one lead and its one hit over speech, and nothing of the first attempt");
        }
    }
}
