// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The OS-agnostic mixer core, driven through fake sources, each mixing itself, and the fake output on every OS.
/// </summary>
public sealed class MixerCoreTests
{
    private const int Frames = 256;

    [Fact]
    public void BufferedOutput_RendersMissedCyclesOnlyThroughTheBufferDuration()
    {
        using var output = new FakeMixerOutput(bufferedTime: TimeSpan.FromMilliseconds(20));
        TimeSpan due = output.Period;
        Assert.Equal(1L, output.NextCycle(1, due + TimeSpan.FromMilliseconds(5)));
        Assert.Equal(1L, output.NextCycle(1, due + TimeSpan.FromMilliseconds(20)));
        Assert.Equal(0L, output.SkippedCycles);

        // Check the actual delay before rounding it down to a whole number of cycles.
        Assert.Equal(5L, output.NextCycle(1, due + TimeSpan.FromMilliseconds(20) + TimeSpan.FromTicks(1)));
        Assert.Equal(4L, output.SkippedCycles);
        Assert.Equal(6L, output.NextCycle(1, due + TimeSpan.FromMilliseconds(25)));
        Assert.Equal(9L, output.SkippedCycles);
    }

    [Fact]
    public void RenderCycle_SumsSourcesAndSpeechAtUnityAndQueuesTheSameBlockForTheSink()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        _ = core.Register(new ConstantSource(0.25f, 0.5f));
        _ = core.Register(new ConstantSource(0.125f, -0.25f));
        core.QueueSpeech(Enumerable.Repeat(0.0625f, Frames).ToArray());
        float[] left = new float[Frames];
        float[] right = new float[Frames];
        core.RenderCycle(left, right, 5_000_000);
        var log = new SinkLog();
        core.DrainTo(LoggingSink.Create(log));
        Assert.Equal(0.4375f, left[10], 6);
        Assert.Equal(0.3125f, right[10], 6);
        Assert.Equal(new AudioFormat(2, MixerCore.SampleRate), log.Format);
        Assert.Equal(left, Assert.Single(log.Packets));
        Assert.Equal(right, Assert.Single(log.RightPackets));
        Assert.Equal(Frames, core.SpeechFramesMixed);
        Assert.Equal(1, core.Cycles);
        Assert.Equal(Frames, core.LastCycleFrames);
    }

    [Fact]
    public void RenderCycle_ClearsTheWholeCycleAndMixesAtMostTheCycleLimit()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        _ = core.Register(new ConstantSource(1f, 1f));
        int frames = MixerCore.MaximumCycleFrames + 16;
        float[] left = Enumerable.Repeat(9f, frames).ToArray();
        float[] right = Enumerable.Repeat(9f, frames).ToArray();
        core.RenderCycle(left, right, 0);
        Assert.Equal(1f, left[MixerCore.MaximumCycleFrames - 1]);
        Assert.Equal(0f, left[MixerCore.MaximumCycleFrames]);
        Assert.Equal(0f, right[^1]);
    }

    [Fact]
    public void TheFirstCycleAtHostZero_IsPlacedWithoutAFailure()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();

        core.RenderCycle(new float[Frames], new float[Frames], 0);

        Assert.Null(core.Failure);
        Assert.Equal(0, core.FrameAt(0));
        Assert.Equal(0, core.Reanchors);
        Assert.Equal(0, core.LargestDrift);
    }

    // A simulation of the Linux ALSA fallback's loop (LinuxAlsaOutput.Run): 240-frame cycles, a wait only while more than two
    // cycles are written ahead of the clock, the wait ending one cycle ahead. Stamped at the render's own moment, cycles
    // rendered back to back share a stamp, and the mixer places them again a whole cycle apart; stamped from the frames
    // written, as the output now stamps them, the sequence never breaks. A simulation of the code's pacing, not a run on Linux.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void TheAlsaFallbacksPacing_StampedFromTheFramesWritten_NeverBreaksTheSequence(bool fromFramesWritten, bool placedAgain)
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        const int CycleFrames = 240;
        var core = new MixerCore();
        float[] left = new float[CycleFrames];
        float[] right = new float[CycleFrames];
        const long Origin = 1_000_000_000_000;
        long elapsedFrames = 0;
        for (long cycle = 0; cycle < 2_000; cycle++)
        {
            long ahead = (cycle * CycleFrames) - elapsedFrames;
            if (ahead > 2 * CycleFrames)
            {
                elapsedFrames += ahead - CycleFrames;
            }

            long stampFrames = fromFramesWritten ? cycle * CycleFrames : elapsedFrames;
            core.RenderCycle(left, right, Origin + (stampFrames * 1_000_000_000 / IMixer.SampleRate));
        }

        Assert.Null(core.Failure);
        Assert.Equal(placedAgain, core.Reanchors > 0);
    }

    [Fact]
    public void RenderCycle_WithNoSourceOrSpeech_QueuesNothing()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        float[] left = new float[Frames];
        float[] right = new float[Frames];
        for (int cycle = 0; cycle < 2000; cycle++)
        {
            core.RenderCycle(left, right, cycle);
        }

        var log = new SinkLog();
        core.DrainTo(LoggingSink.Create(log));
        Assert.Empty(log.Packets);
        Assert.Null(core.Failure);
    }

    [Fact]
    public void RenderCycle_RecordsASourceFailureAndKeepsCounting()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        _ = core.Register(new ThrowingSource());
        core.RenderCycle(new float[Frames], new float[Frames], 0);
        CallbackFailure failure = Assert.IsType<CallbackFailure>(core.Failures.First);
        Assert.Same(CallbackSites.MixerRender, failure.Site);
        Assert.False(failure.Expected);
        Assert.IsType<InvalidOperationException>(failure.Exception);
        Assert.Equal("Unexpected System.InvalidOperationException at the MixerRender callback: source failed", core.Failure);
        Assert.Equal(1, core.Cycles);
        Assert.Equal(0, core.RegisteredSources - 1);
    }

    [Fact]
    public void RenderCycle_RecordsADocumentedDeviceFailureAsExpectedAtTheRenderSite()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        var device = new AudioDeviceException("the device stopped");
        _ = core.Register(new FailingSource(device));

        core.RenderCycle(new float[Frames], new float[Frames], 0);

        CallbackFailure failure = Assert.IsType<CallbackFailure>(core.Failures.First);
        Assert.Same(CallbackSites.MixerRender, failure.Site);
        Assert.True(failure.Expected);
        Assert.Same(device, failure.Exception);
        Assert.Equal("the device stopped", core.Failure);
    }

    [Fact]
    public void RenderCycle_DoesNotSwallowAFatalFailure()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        _ = core.Register(new FailingSource(new InsufficientExecutionStackException()));

        Assert.Throws<InsufficientExecutionStackException>(() => core.RenderCycle(new float[Frames], new float[Frames], 0));

        Assert.Null(core.Failures.First);
        Assert.Equal(1, core.Cycles);
    }

    [Fact]
    public void Register_TwiceKeepsOneRegistrationAndUnregisterOfAnUnknownSourceReturns()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        var source = new ConstantSource(0.25f, 0.25f);
        IMixerClaim first = core.Register(source);
        IMixerClaim second = core.Register(source);
        Assert.Same(first, second);
        Assert.Equal(1, core.RegisteredSources);
        core.Unregister(new ConstantSource(0f, 0f));
        Assert.Equal(1, core.RegisteredSources);
        core.Unregister(source);
        Assert.Equal(0, core.RegisteredSources);
        Assert.False(first.InCallback);
    }

    [Fact]
    public void DrainTo_HandsOverTheSoundThenTheEndOfTheSilenceAfterIt_OnceEach()
    {
        var core = new MixerCore();
        var calls = new List<string>();
        IPlatformBrowserAudioSink sink = DelegatingAudioSink.Create((_, _) => { }, (_, frames, pts) => calls.Add($"packet {pts} ms"), () => { }, _ => { }, pts => calls.Add($"silent through {pts} ms"));
        core.QueueSpeech(Enumerable.Repeat(0.5f, Frames).ToArray());

        // 256 frames at 48 kHz last 5.333 ms: the sound cycle at 10 ms, then silent cycles at 15.333 and 20.666 ms; the
        // silence is known to the start of the last one.
        core.RenderCycle(new float[Frames], new float[Frames], 10_000_000);
        core.RenderCycle(new float[Frames], new float[Frames], 15_333_333);
        core.RenderCycle(new float[Frames], new float[Frames], 20_666_666);
        core.DrainTo(sink);
        core.DrainTo(sink);

        Assert.Equal(["packet 10 ms", "silent through 20 ms"], calls);
    }

    [Fact]
    public void DrainTo_NeverReportsSilencePastTheSoundAfterIt_WhenTheOutputRendersCyclesBackToBack()
    {
        var core = new MixerCore();
        var calls = new List<string>();
        IPlatformBrowserAudioSink sink = DelegatingAudioSink.Create((_, _) => { }, (_, frames, pts) => calls.Add($"packet {pts} ms"), () => { }, _ => { }, pts => calls.Add($"silent through {pts} ms"));

        // libpulse asks for several cycles at once and each is stamped when it is rendered: the silent cycle at 10 ms is
        // followed by sound stamped at 12 ms, before the silent cycle's 5.333 ms would have ended.
        core.RenderCycle(new float[Frames], new float[Frames], 10_000_000);
        core.DrainTo(sink);
        core.QueueSpeech(Enumerable.Repeat(0.5f, Frames).ToArray());
        core.RenderCycle(new float[Frames], new float[Frames], 12_000_000);
        core.DrainTo(sink);

        Assert.Equal(["silent through 10 ms", "packet 12 ms"], calls);
    }

    [Fact]
    public void DrainTo_ReportsNoSilenceBeforeAnySilentCycle()
    {
        var core = new MixerCore();
        var silences = new List<long>();
        core.DrainTo(DelegatingAudioSink.Create((_, _) => { }, (_, _, _) => { }, () => { }, _ => { }, silences.Add));

        Assert.Empty(silences);
    }

    [Fact]
    public void DrainTo_ReportsTheFirstFailureOnceAndRunsTheMainThreadTick()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        int ticks = 0;
        core.MainThreadTick = () => ticks++;
        _ = core.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("first"));
        _ = core.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("second"));
        var log = new SinkLog();
        IPlatformBrowserAudioSink sink = LoggingSink.Create(log);
        core.DrainTo(sink);
        core.DrainTo(sink);
        Assert.Equal(["first"], log.Errors);
        Assert.Equal(2, ticks);
    }

    [Fact]
    public async Task Unregister_WaitsForTheRunningMixCallAndTheRunningCycleSkipsALaterRemovedSource()
    {
        // Its pauses end at once on a clock that stands still, so the removal waits exactly as long as the mix call runs.
        InstantWaitClock clock = InstantWaitClock.Create();
        using TestLayer layer = Begin(clock);
        var core = new MixerCore();
        using var blocking = new BlockingSource();
        var counted = new CountingSource();
        _ = core.Register(blocking);
        _ = core.Register(counted);
        Task render = DedicatedThread.Run(() => core.RenderCycle(new float[Frames], new float[Frames], 0));
        try
        {
            blocking.Entered.Wait();
            core.Unregister(counted);
            Task removal = DedicatedThread.Run(() => core.Unregister(blocking));
            Assert.NotNull(await ObservedClock.NextTimerAsync(clock.Waits, removal).ConfigureAwait(true));
            Assert.False(removal.IsCompleted, "Removal must not return while the source's mix call still runs.");
            blocking.Release.Set();
            await removal.ConfigureAwait(true);
        }
        finally
        {
            // The held mix call waits without a limit, so it is released on every path before its events are disposed.
            blocking.Release.Set();
            await render.ConfigureAwait(true);
        }

        Assert.Equal(0, counted.Calls);
        Assert.Equal(0, core.RegisteredSources);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FakeOutput_StartsAfterItsFirstCycleAndStops(bool buffered)
    {
        InstantWaitClock clock = InstantWaitClock.Create();
        using TestLayer layer = Begin(clock);
        var core = new MixerCore();
        _ = core.Register(new ConstantSource(0.5f, 0.5f));
        using var output = new FakeMixerOutput(bufferedTime: buffered ? TimeSpan.FromMilliseconds(20) : null);
        output.Open(core, clock);
        Assert.True(core.Cycles >= 1);
        Assert.Throws<InvalidOperationException>(() => output.Open(core, clock));
        output.Close();
        long stopped = core.Cycles;
        output.Close();
        Assert.Equal(stopped, core.Cycles);
        Assert.Equal(FakeMixerOutput.CycleFrames, core.LastCycleFrames);
    }

    [Theory]
    [InlineData(false, "The audio output produced no render callback within three seconds.")]
    [InlineData(true, "The audio output produced no render callback within three seconds: the stream never opened.")]
    public async Task WaitForFirstCycle_FailsAfterThreeSecondsWithoutACycle(bool withCause, string expected)
    {
        // Time moves only by each pause the wait asks for, so its three seconds pass on the fake clock alone. An output
        // that gives its own cause has it appended to the message.
        var time = new FakeTimeProvider();
        var pauses = Channel.CreateUnbounded<TimeSpan>();
        TimeProvider clock = ObservedClock.Create(time, pauses.Writer);
        long before = clock.GetTimestamp();
        Action start = withCause
            ? () => MixerOutputStart.WaitForFirstCycle(() => 0, clock, () => "the stream never opened.")
            : () => MixerOutputStart.WaitForFirstCycle(() => 0, clock);
        Task wait = DedicatedThread.Run(start);
        while (await ObservedClock.NextTimerAsync(pauses.Reader, wait).ConfigureAwait(true) is { } pause)
        {
            time.Advance(pause);
        }

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => wait).ConfigureAwait(true);
        Assert.Equal(expected, failure.Message);
        Assert.True(clock.GetElapsedTime(before) >= TimeSpan.FromSeconds(3));
    }

    /// <summary>Begins the test's layer: the mixer records its callback failures and waits on the given clock.</summary>
    [Fact]
    public void ARecordingDropAlone_FailsTheRecording_AndCountsNoOutputFailure()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        Overflow(core);

        var log = new SinkLog();
        core.DrainTo(LoggingSink.Create(log));

        Assert.Single(log.Errors);
        Assert.Contains("mixed audio blocks were dropped", log.Errors[0], StringComparison.Ordinal);
        Assert.Equal("MixedQueue", Assert.IsType<CallbackFailure>(core.Failures.First).Site.ToString());
        Assert.Equal(0, core.OutputFailures);
        Assert.Null(core.OutputFailure);
    }

    [Fact]
    public void ARecordingDropThenARenderFailure_CountsTheOutputFailure_ThoughTheDropIsTheFailureKeptFirst()
    {
        using TestLayer layer = Begin(new FakeTimeProvider());
        var core = new MixerCore();
        Overflow(core);
        core.DrainTo(LoggingSink.Create(new SinkLog()));

        _ = core.Register(new ThrowingSource());
        core.RenderCycle(new float[Frames], new float[Frames], 0);

        Assert.Contains("dropped", core.Failure, StringComparison.Ordinal);
        Assert.Equal(1, core.OutputFailures);
        Assert.Equal("source failed", core.OutputFailure);
    }

    [Fact]
    public void TheMixerOutputStep_LosesAnOutputFailureRecordedBeforeItStarted_EvenBehindARecordingDrop()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(new FakeTimeProvider()).Use(core);
        Overflow(core);
        core.DrainTo(LoggingSink.Create(new SinkLog()));
        _ = core.RecordFailure(CallbackSites.MixerRender, new AudioDeviceException("The output device was lost."));
        var step = new MixerOutputStep();
        var evidence = new LoggedEvidence();

        Task started = step.StartAsync(evidence, CancellationToken.None);

        Assert.True(started.IsCompletedSuccessfully);
        Assert.Equal(["lost: the mixer's output recorded 1 failure(s) since it started, first: The output device was lost."], evidence.Reports);
        Assert.Equal("unproven", step.Proof);
    }

    [Fact]
    public void TheMixerOutputStep_ProvenAfterARecordingDrop_LosesAnOutputFailureAtTheCommit_AndNotBefore()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(new FakeTimeProvider()).Use(core);
        Overflow(core);
        core.DrainTo(LoggingSink.Create(new SinkLog()));
        var step = new MixerOutputStep();
        var evidence = new LoggedEvidence();

        Assert.True(step.StartAsync(evidence, CancellationToken.None).IsCompletedSuccessfully);
        step.CheckBeforeCommit();
        Assert.Empty(evidence.Reports);
        core.RenderCycle(new float[Frames], new float[Frames], 2000);
        step.Observe();
        step.CheckBeforeCommit();
        Assert.Equal(["ready"], evidence.Reports);
        Assert.StartsWith("2001 cycles rendered, no output failure since the mixer started", step.Proof, StringComparison.Ordinal);

        _ = core.RecordFailure(CallbackSites.MixerRender, new AudioDeviceException("The Windows audio output lost its render endpoint."));
        step.CheckBeforeCommit();
        step.CheckBeforeCommit();

        Assert.Equal(["ready", "lost: the mixer's output recorded a failure before the transition"], evidence.Reports);
    }

    [Fact]
    public void TheMixerOutputStep_IsProvenForEachAttemptOnlyByACycleRenderedAfterThatAttemptStarted()
    {
        // The mixer ran through a first attempt that was proven and then lost: the second attempt's step has no proof until
        // the output renders again, however many cycles it rendered before.
        var core = new MixerCore();
        using TestLayer layer = Begin(new FakeTimeProvider()).Use(core);
        var step = new MixerOutputStep();
        var first = new LoggedEvidence();
        Assert.True(step.StartAsync(first, CancellationToken.None).IsCompletedSuccessfully);
        core.RenderCycle(new float[Frames], new float[Frames], 0);
        step.Observe();
        Assert.Equal(["ready"], first.Reports);

        var second = new LoggedEvidence();
        Assert.True(step.StartAsync(second, CancellationToken.None).IsCompletedSuccessfully);
        step.Observe();
        step.CheckBeforeCommit();

        Assert.Empty(second.Reports);
        Assert.Equal("unproven", step.Proof);

        core.RenderCycle(new float[Frames], new float[Frames], Frames);
        step.Observe();

        Assert.Equal(["ready"], second.Reports);
        Assert.Equal(["ready"], first.Reports);
    }

    // Renders sounding cycles until the mixed queue, never drained, has dropped blocks.
    /// <summary>
    /// The PR 352 osx-x64 capture's geometry: the 880 Hz tone in 512-frame packets, half of one pull (samples 1280 to 1535)
    /// silent, and the last 256 samples silent where the close cut it. Both stretches are reported and neither counts as
    /// sounding, so the tone measures 880 Hz; counted as sounding they measured it 801 Hz.
    /// </summary>
    [Fact]
    public void ATonesHalfPullDropoutAndCutTail_AreReportedAndNotMeasured()
    {
        float[] tone = Tone(880, 6144);
        Array.Clear(tone, 1280, 256);
        Array.Clear(tone, 5888, 256);
        SinkLog.Tone heard = Assert.Single(Logged(512, tone, Silence(512)).Tones());
        Assert.InRange(heard.Hertz, 870, 890);
        Assert.Equal(6144, heard.Samples);
        Assert.Equal<SinkLog.Interruption>([new(1280, 256), new(5888, 256)], heard.Interruptions);
        Assert.Equal(5632, heard.Sounding);
        Assert.True(heard.Ended, "A quiet packet followed the tone, with no close requested.");
    }

    /// <summary>
    /// The November 30 case (commit 1ec46847, CI 46501666173, osx-x64), reconstructed: the run's artifacts are gone. 4 ms of
    /// silence inside the 880 Hz tone with the rate converter's ringing, alternating samples below 0.01, at both edges. The
    /// ringing counts no crossings and, with the silence, no sounding samples.
    /// </summary>
    [Fact]
    public void ATonesDropoutWithRingingAtItsEdges_IsOneQuietStretch_Reconstructed()
    {
        float[] tone = Tone(880, 19456);
        Array.Clear(tone, 9000, 192);
        for (int sample = 0; sample < 16; sample++)
        {
            tone[9000 - 16 + sample] = sample % 2 == 0 ? 0.005f : -0.005f;
            tone[9192 + sample] = sample % 2 == 0 ? 0.005f : -0.005f;
        }

        SinkLog.Tone heard = Assert.Single(Logged(512, tone, Silence(512)).Tones());
        Assert.InRange(heard.Hertz, 870, 890);
        SinkLog.Interruption quiet = Assert.Single(heard.Interruptions);
        Assert.True(quiet.StartSample <= 9000 - 16 && quiet.StartSample + quiet.Samples >= 9192 + 16, $"The quiet stretch {quiet} does not hold the ringing and the silence.");
    }

    /// <summary>Contiguous tones, the page's two: each measures its own pitch with no quiet stretch.</summary>
    /// <param name="hertz">The tone's pitch.</param>
    [Theory]
    [InlineData(440)]
    [InlineData(880)]
    public void AContiguousTone_MeasuresItsPitch_WithNoQuietStretch(int hertz)
    {
        SinkLog.Tone heard = Assert.Single(Logged(512, Tone(hertz, 19456), Silence(512)).Tones());
        Assert.InRange(heard.Hertz, hertz * 0.99, hertz * 1.01);
        Assert.Empty(heard.Interruptions);
    }

    /// <summary>
    /// A wrong pitch is not moved into a band by a gap, and a run half at the wrong pitch is not moved into the right band:
    /// 660 Hz with the PR 352 dropout stays 660 Hz, and 440 Hz then 880 Hz in one run averages about 660 Hz.
    /// </summary>
    [Fact]
    public void AWrongPitch_AloneWithADropout_OrBesideTheRightOne_StaysOutOfTheBands()
    {
        float[] other = Tone(660, 6144);
        Array.Clear(other, 1280, 256);
        SinkLog.Tone alone = Assert.Single(Logged(512, other, Silence(512)).Tones());
        SinkLog.Tone mixed = Assert.Single(Logged(512, [.. Tone(440, 9728), .. Tone(880, 9728)], Silence(512)).Tones());
        Assert.InRange(alone.Hertz, 640, 680);
        Assert.InRange(mixed.Hertz, 640, 680);
    }

    /// <summary>
    /// The least evidence a tone needs is 4800 sounding samples: a single 4800-sample packet is one, 4799 is none, a run
    /// padded past 4800 by silence is none, nothing sounding is none, and a near-silent tone (peak under 0.05) is none.
    /// </summary>
    [Fact]
    public void ATone_NeedsFortyEightHundredSoundingSamples_AndAnAudibleStart()
    {
        Assert.Single(Logged(4800, Tone(880, 4800), Silence(4800)).Tones());
        Assert.Empty(Logged(4799, Tone(880, 4799), Silence(4799)).Tones());
        float[] padded = Tone(880, 5120);
        Array.Clear(padded, 1024, 512);
        Assert.Empty(Logged(512, padded, Silence(512)).Tones());
        Assert.Empty(Logged(512, Silence(19456)).Tones());
        Assert.Empty(Logged(512, [.. Tone(880, 19200, 0.03f), .. Silence(256)], Silence(512)).Tones());
    }

    /// <summary>
    /// A tone ends only when a quiet packet follows it before the close request: one still sounding when the close was
    /// requested, or when what was received ends, is cut off, whatever its pitch.
    /// </summary>
    [Fact]
    public void ATone_EndsOnlyOnAQuietPacketBeforeTheClose()
    {
        SinkLog beforeClose = Logged(512, Tone(880, 6144), Silence(512));
        beforeClose.PacketsAtCloseRequest = beforeClose.Packets.Count;
        SinkLog atClose = Logged(512, Tone(880, 6144));
        atClose.PacketsAtCloseRequest = atClose.Packets.Count;
        LoggingSink.Create(atClose).OnAudioPacket(Silence(1024), 512, 0);
        Assert.True(Assert.Single(beforeClose.Tones()).Ended, "The quiet packet arrived before the close request.");
        Assert.False(Assert.Single(atClose.Tones()).Ended, "The tone was still sounding when the close was requested.");
        Assert.False(Assert.Single(Logged(512, Tone(880, 6144)).Tones()).Ended, "Nothing followed the tone.");
    }

    /// <summary>
    /// Tones keep their order and the speech before them: the first at speech position 0, the second after 5000 speech
    /// frames; a run during which speech advances is no tone.
    /// </summary>
    [Fact]
    public void Tones_KeepTheirOrderAndTheSpeechBeforeThem()
    {
        long speech = 0;
        var log = new SinkLog { SpeechProgress = () => speech };
        IPlatformBrowserAudioSink sink = LoggingSink.Create(log);
        void Send(float[] samples)
        {
            for (int start = 0; start < samples.Length; start += 512)
            {
                sink.OnAudioPacket([.. samples.AsSpan(start, 512), .. samples.AsSpan(start, 512)], 512, 0);
            }
        }

        Send([.. Tone(440, 19200), .. Silence(768)]);
        float[] during = Tone(880, 6144);
        for (int start = 0; start < during.Length; start += 512)
        {
            speech += 512;
            sink.OnAudioPacket([.. during.AsSpan(start, 512), .. during.AsSpan(start, 512)], 512, 0);
        }

        speech = 5000;
        Send([.. Silence(512), .. Tone(880, 19200), .. Silence(768)]);
        IReadOnlyList<SinkLog.Tone> tones = log.Tones();
        Assert.Equal(2, tones.Count);
        Assert.Equal((0L, 5000L), (tones[0].SpeechFramesBefore, tones[1].SpeechFramesBefore));
        Assert.InRange(tones[0].Hertz, 400, 480);
        Assert.InRange(tones[1].Hertz, 820, 940);
    }

    /// <summary>A tone at 48 kHz, amplitude 0.25 as the page's gain gives it unless another is given.</summary>
    /// <param name="hertz">Its pitch.</param>
    /// <param name="samples">Its length.</param>
    /// <param name="amplitude">Its amplitude.</param>
    /// <returns>Its samples.</returns>
    private static float[] Tone(double hertz, int samples, float amplitude = 0.25f) =>
        [.. Enumerable.Range(0, samples).Select(sample => amplitude * (float)Math.Sin(2 * Math.PI * hertz * sample / 48000))];

    private static float[] Silence(int samples) => new float[samples];

    /// <summary>A sink log of the samples given, in order, sent as packets of <paramref name="frames"/> frames, the same on both channels.</summary>
    /// <param name="frames">Each packet's frames; each part's length is a multiple of it.</param>
    /// <param name="parts">The samples, in order.</param>
    /// <returns>The log.</returns>
    private static SinkLog Logged(int frames, params float[][] parts)
    {
        var log = new SinkLog();
        IPlatformBrowserAudioSink sink = LoggingSink.Create(log);
        float[] samples = [.. parts.SelectMany(part => part)];
        for (int start = 0; start < samples.Length; start += frames)
        {
            sink.OnAudioPacket([.. samples.AsSpan(start, frames), .. samples.AsSpan(start, frames)], frames, 0);
        }

        return log;
    }

    private static void Overflow(MixerCore core)
    {
        _ = core.Register(new ConstantSource(0.25f, 0.25f));
        float[] left = new float[Frames];
        float[] right = new float[Frames];
        for (int cycle = 0; cycle < 2000; cycle++)
        {
            core.RenderCycle(left, right, cycle);
        }
    }

    private static TestLayer Begin(TimeProvider clock) =>
        TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures().Use(clock);

    /// <summary>A redirected stream for these tests: it mixes itself.</summary>
    private abstract record TestSource : IMixerSource
    {
        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle) => Mix(left, right);

        internal abstract void Mix(Span<float> left, Span<float> right);
    }

    private sealed record ConstantSource(float LeftValue, float RightValue) : TestSource
    {
        internal override void Mix(Span<float> left, Span<float> right)
        {
            for (int frame = 0; frame < left.Length; frame++)
            {
                left[frame] += LeftValue;
                right[frame] += RightValue;
            }
        }
    }

    private sealed record ThrowingSource : TestSource
    {
        internal override void Mix(Span<float> left, Span<float> right) => throw new InvalidOperationException("source failed");
    }

    private sealed record FailingSource(Exception Failure) : TestSource
    {
        internal override void Mix(Span<float> left, Span<float> right) => throw Failure;
    }

    private sealed record CountingSource : TestSource
    {
        internal int Calls { get; private set; }

        internal override void Mix(Span<float> left, Span<float> right) => Calls++;
    }

    private sealed record BlockingSource : TestSource, IDisposable
    {
        internal ManualResetEventSlim Entered { get; } = new(false);

        internal ManualResetEventSlim Release { get; } = new(false);

        public void Dispose()
        {
            Entered.Dispose();
            Release.Dispose();
        }

        internal override void Mix(Span<float> left, Span<float> right)
        {
            Entered.Set();
            Release.Wait();
        }
    }

    /// <summary>A step's evidence handle that logs each report.</summary>
    private sealed class LoggedEvidence : IStartupEvidence
    {
        internal List<string> Reports { get; } = [];

        public void ReportReady() => Reports.Add("ready");

        public void ReportLost(string reason) => Reports.Add("lost: " + reason);
    }
}
