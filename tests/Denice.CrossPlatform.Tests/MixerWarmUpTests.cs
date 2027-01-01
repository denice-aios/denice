// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Startup;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The start's warm-up in the mixer (#335): Lead-in 50's static and hum are heard only as the current page's own browser
/// stream delivers them, through a bounded delay, and the hit only once the start's final boundary commits. Each negative
/// case keeps the native mixer healthy (speech plays throughout) and silences, mutes, replaces or cuts the browser's part:
/// the browser audio evidence is lost, the lead falls silent and the hit is withheld.
/// </summary>
public sealed class MixerWarmUpTests : IDisposable
{
    internal const int Cycle = 480;
    internal const long HeardFrom = 48_000;
    internal const float Speech = 0.0001f;
    internal const int Bound = 4_800;

    internal static readonly HostSound Sound = HostSound.Inviting;
    internal static readonly HostSound Hit = Sound.FromCue();
    internal static readonly long HitAt = HeardFrom + Sound.CueFrame;

    // The coordinator reads its plan and each attempt's steps from the lookup, so every test runs in a layer of its own that
    // registers exactly its steps, with nothing of production's.
    // The mixer's wait for a stream's callback to return (MixerCore.WaitWhileInCallback) reads the clock; its waits end at once.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly TestLayer _layer;
    private readonly ITestOutputHelper _output;

    public MixerWarmUpTests(ITestOutputHelper output)
    {
        _output = output;
        _layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock);
    }

    /// <inheritdoc />
    public void Dispose() => _layer.Dispose();

    [Fact]
    public void TheCurrentPagesStaticAndHum_AreHeardAtTheirPlannedFrames_AndTheHitFollowsThemWithNoGapOrOverlap() =>
        HeardExactly(new WarmUpRun(_layer));

    [Fact]
    public void CycleStampsThatJitterOrDriftByLessThanACycle_KeepTheLeadAndHitExact()
    {
        // A real output stamps each cycle's host moment on its own: the stamp jitters by microseconds and the device's clock
        // drifts from the host's, so a stamp rounds a frame early or late. The mixer still renders every frame once, in order.
        var run = new WarmUpRun(_layer) { Stamped = Jittered };
        HeardExactly(run);
    }

    [Fact]
    public void AContinuousSampleClockBehindTheHostAtArming_KeepsTheLeadAndHitExactAcrossBunchedCallbacks()
    {
        var run = new WarmUpRun(_layer)
        {
            CaptureLag = 75_000_000,
            Stamped = frame => frame == HeardFrom ? -10_000_000 : 0,
        };
        HeardExactly(run);
        run.Reanchors.Should().Be(0);
    }

    [Fact]
    public void ASilentPage_WithTheNativeMixerPlaying_LosesTheEvidenceAndWithholdsTheHit()
    {
        var run = new WarmUpRun(_layer);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Coordinator.WaitingFor.Should().Be("browser audio (the browser's static and hum did not arrive in time)");
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        mixed.Should().AllBeEquivalentTo(Speech, "only the native mixer's own speech is heard: no lead and no hit");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALeadStartingAfterTheEvidenceWasLost_IsNeverHeard_WhateverThePagesReleaseDoes(bool cancelledFirst)
    {
        // The page started the lead late (or the attempt was cancelled first), and its stream joins only then: nothing of it
        // is heard, though the page's release has not run and the stream stays registered.
        var run = new WarmUpRun(_layer);
        if (cancelledFirst)
        {
            run.Lead.Cancel();
        }

        _ = run.RenderThrough(HeardFrom + Bound);
        run.Lead.Status.Should().Be(cancelledFirst ? BrowserLeadIn.LeadStatus.Cancelled : BrowserLeadIn.LeadStatus.Missing);
        _ = run.PageStream(HeardFrom + Bound + Cycle);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        mixed.Should().AllBeEquivalentTo(Speech, "only the native mixer's own speech is heard: no late lead and no hit");
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
    }

    [Fact]
    public void APageMutedAfterPrefill_IsNeverHeard_AndTheHitIsWithheld()
    {
        // Muted before any of the lead was heard: the prefilled frames were the page's lead, so they are dropped, never heard
        // late or live, and the lead never arrives.
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(HeardFrom - 2_000, mutedFromLeadFrame: 1_200);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        mixed.Should().AllBeEquivalentTo(Speech, "no static or hum is heard at any moment, and no hit");
    }

    [Theory]
    [InlineData(60_000, false)]
    [InlineData(30_000, true)]
    public void APageMutedOrCorruptedOnceTheLeadIsHeard_FallsSilentAtOnce_AndTheHitIsWithheld(int leadFrame, bool corrupt)
    {
        // Muted, or one frame differing while the rest of the lead stays exact: the evidence is lost at that frame, the lead
        // is heard exactly up to the loss and not at all after it, neither delayed nor live, and no hit follows.
        var run = new WarmUpRun(_layer);
        long start = HeardFrom - 2_000;
        _ = corrupt ? run.PageStream(start, corruptLeadFrame: leadFrame) : run.PageStream(start, mutedFromLeadFrame: leadFrame);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Differed);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        long lostCycle = (start + leadFrame) / Cycle * Cycle;
        mixed.Skip((int)lostCycle).Should().AllBeEquivalentTo(Speech, "nothing of that stream is heard after the loss, and no hit");
        float[] heard = Sound.LeadLeft[..(int)(lostCycle - HeardFrom)].ToArray().Select(value => value + Speech).ToArray();
        mixed.AsSpan((int)HeardFrom, heard.Length).SequenceEqual(heard).Should().BeTrue("before the loss the exact lead was heard at its planned frames");
    }

    [Theory]
    [InlineData(0.25f)]
    [InlineData(0f)]
    public void AnotherStreamThatMatchesTheLeadForSeveralCyclesThenGoesOn_LosesNoneOfItsSound(float after)
    {
        // Open decision: with 0 after the matching frames, this stream cannot be told from the page's lead with the page
        // muted (APageMutedAfterPrefill_IsNeverHeard_AndTheHitIsWithheld) without knowing which page made the stream.
        var run = new WarmUpRun(_layer);
        const long Start = 10_000;
        const int Matching = (Cycle * 3) + 100;
        run.Register(new PrefixSource(Start, Matching, after));

        float[] mixed = run.RenderThrough(30_000);

        long diverged = Start + Matching;
        long cycle = diverged / Cycle * Cycle;
        int taken = (int)(cycle - Start);
        int sounding = Math.Min(Sound.LeadLeft.IndexOfAnyExcept(0f), Sound.LeadRight.IndexOfAnyExcept(0f));
        float[] expected = new float[30_000];
        Array.Fill(expected, Speech);
        for (long frame = cycle; frame < 30_000; frame++)
        {
            float own = frame < diverged ? Sound.LeadLeft[(int)(frame - Start)] : after;
            int late = (int)(frame - cycle);
            float returned = late < taken - sounding ? Sound.LeadLeft[sounding + late] : 0f;
            expected[frame] = own + Speech + returned;
        }

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Waiting, "it was never the lead, and the lead's moment has not come");
        int differs = Enumerable.Range(0, expected.Length).FirstOrDefault(frame => BitConverter.SingleToInt32Bits(mixed[frame]) != BitConverter.SingleToInt32Bits(expected[frame]), -1);
        differs.Should().Be(-1, "every frame it played is heard: its frames from earlier cycles late, across cycles, and the rest where they were");
    }

    [Fact]
    public void AnEarlierPagesStream_EvenPlayingTheExactLead_CannotProveTheCurrentPage()
    {
        var run = new WarmUpRun(_layer, oldPageBeforeArming: true);

        _ = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing, "only a stream that joined after the attempt armed can carry its lead");
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
    }

    [Fact]
    public void AnUnrelatedStream_IsMixedUnchanged_AndProvesNothing()
    {
        var run = new WarmUpRun(_layer);
        run.Register(new SignalSource(frame => frame >= 1_000 ? 0.25f : 0f));

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        mixed.Skip(1_000).Should().AllBeEquivalentTo(0.25f + Speech, "unrelated audio is never suppressed or delayed");
    }

    [Fact]
    public void AStreamThatEndsBeforeTheFinalSegment_LosesTheEvidence_AndTheHitIsWithheld()
    {
        var run = new WarmUpRun(_layer);
        LeadSource page = run.PageStream(startFrame: HeardFrom - 2_000);

        _ = run.RenderThrough(HeardFrom + Sound.CueFrame - 2_400);
        run.Unregister(page);
        _ = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
    }

    [Fact]
    public void AWholeLeadArrivingEarlierThanItsBound_IsNeverHeldAndReplayed()
    {
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom - Bound - 2_000);

        _ = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.HeldTooLong, "a saved clip from an earlier point cannot stand in for the live page");
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        run.Mixed.Should().AllBeEquivalentTo(Speech, "the early lead is never heard, live or delayed, and no hit follows");
    }

    [Fact]
    public void ACorruptFrameBeforeAnyOfTheLeadIsHeard_GivesThatStreamBackToTheMix_AndProvesNothing()
    {
        var run = new WarmUpRun(_layer);
        long start = HeardFrom - 2_000;
        _ = run.PageStream(start, corruptLeadFrame: 1_000);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        long rejectedCycle = (start + 1_000) / Cycle * Cycle;
        long after = rejectedCycle + Cycle;
        float[] live = Enumerable.Range((int)(after - start), (int)(start + Sound.CueFrame - after))
            .Select(index => Sound.LeadLeft[index] + Speech).ToArray();
        mixed.AsSpan((int)after, live.Length).SequenceEqual(live).Should().BeTrue("a stream that is no longer a candidate is mixed live and unchanged");
        mixed.Skip((int)HitAt).Should().AllBeEquivalentTo(Speech, "no hit");
    }

    [Fact]
    public void TheCarryingStreamLeavingAfterItsFinalFrame_ButBeforeTheLeadIsHeardToItsEnd_WithholdsTheHit()
    {
        var run = new WarmUpRun(_layer);
        LeadSource page = run.PageStream(startFrame: HeardFrom - 2_000);
        _ = run.RenderThrough(HitAt - 1_000);
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "its final frame arrived 2,000 frames early");

        run.Unregister(page);
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        mixed.Skip((int)HitAt).Should().AllBeEquivalentTo(Speech, "no hit");
    }

    [Fact]
    public void MixerCyclesThatSkipFramesOfTheLead_LoseTheEvidence_AndWithholdTheHit()
    {
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        _ = run.RenderThrough(HeardFrom + 9_600);

        run.SkipFrames(Cycle);
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().BeOneOf([BrowserLeadIn.LeadStatus.Misaligned, BrowserLeadIn.LeadStatus.Differed], "the skipped frames were never heard, and the stream's next frames are not the next lead frames");
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        mixed.Skip((int)(HeardFrom + 9_600 + Cycle)).Should().AllBeEquivalentTo(Speech, "nothing misplaced is heard, and no hit");
    }

    [Fact]
    public void ALostLeadThatPlaysOnPastItsPlannedEnd_StaysOutOfTheMixToItsOwnLastLeadFrame_AndTheStreamsOtherSoundIsHeard()
    {
        // The page's stream starts its lead 2,000 frames early; the mixer then skips 2,608 frames (the osx-x64 runner's desktop
        // loss) that the stream never skips, so its lead plays on 608 frames past the lead's planned last frame.
        const int Skipped = 2_608;
        const float AfterLead = 1f / 512;
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom - 2_000, afterLead: AfterLead);
        long skippedAt = run.RenderThrough(HeardFrom + 48_000).Length;
        run.SkipFrames(Skipped);
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames + Cycle);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Misaligned);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        long leadEnds = HitAt - 2_000 + Skipped;
        mixed[(int)(skippedAt + Skipped)..(int)leadEnds].Should().AllBeEquivalentTo(Speech, "nothing of the lost lead is heard, to its own last frame, and no hit");
        mixed[(int)leadEnds..].Should().AllBeEquivalentTo(Speech + AfterLead, "the stream's sound after its lead is mixed as it is");
    }

    [Fact]
    public void ALostLeadsStream_StaysOutOfTheMixOnceTheNextAttemptArms_AndOnlyTheNextStreamProvesTheNextLead()
    {
        // The first attempt's stream carries its lead exactly; the mixer then skips 2,608 frames that the stream never skips,
        // so the lead is lost. The next attempt arms while that stream plays on with the rest of the same lead, which overlaps
        // the next lead's first frames, and a new stream, joined after the re-arming, carries the next lead.
        const int Skipped = 2_608;
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom);
        long skippedAt = run.RenderThrough(HeardFrom + 48_000).Length;
        run.SkipFrames(Skipped);
        int rearmedAt = run.RenderThrough(skippedAt + Skipped + (Cycle * 2)).Length;
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Misaligned);

        int nextHeardFrom = rearmedAt + 48_000;
        Attempt next = run.Rearm(nextHeardFrom);
        _ = run.PageStream(startFrame: nextHeardFrom);
        int nextHitAt = nextHeardFrom + Sound.CueFrame;
        float[] mixed = run.RenderThrough(nextHitAt + Hit.Frames);

        next.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "the stream that joined after the re-arming carries the next lead, and the lost lead never takes it");
        next.Cue.State.Should().Be(CueHit.HitState.Released);
        (HeardFrom + Sound.CueFrame + Skipped).Should().BeGreaterThan(nextHeardFrom, "the old stream's lead still plays when the next lead is heard");

        // From the re-arming to the next hit's end: one successful attempt, with nothing of the old stream's lead.
        float[] expected = OneAttemptOverSpeech(rearmedAt, nextHeardFrom);
        mixed.AsSpan(rearmedAt, expected.Length).SequenceEqual(expected).Should().BeTrue("one lead and its hit over speech, with nothing of the lost lead");
    }

    [Fact]
    public void ACycleSkipAcrossTheLeadBeforeAnyStreamJoined_LeavesTheNextAttemptsStreamWholeForItsLead_AndOnlyItsHitPlays()
    {
        // No stream has joined when the mixer's cycles skip 2,608 frames across the frame the lead is heard from: the lead is
        // lost with nothing received, and the lost lead never has a stream of its own. The next attempt arms, and the first
        // stream to join, after the re-arming, carries the next lead: the lost lead takes none of it, and its hit never plays.
        const int Skipped = 2_608;
        var run = new WarmUpRun(_layer);
        long skippedAt = run.RenderThrough(HeardFrom - (Cycle * 4)).Length;
        run.SkipFrames(Skipped);
        int rearmedAt = run.RenderThrough(skippedAt + Skipped + (Cycle * 2)).Length;
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Misaligned);
        run.Lead.Received.Should().Be(0, "no stream had joined when the cycles skipped across the lead's first frame");
        (skippedAt + Skipped).Should().BeGreaterThan(HeardFrom, "the skip carries the cycles past the lead's first frame");

        int nextHeardFrom = rearmedAt + 48_000;
        Attempt next = run.Rearm(nextHeardFrom);
        _ = run.PageStream(startFrame: nextHeardFrom);
        int nextHitAt = nextHeardFrom + Sound.CueFrame;
        float[] mixed = run.RenderThrough(nextHitAt + Hit.Frames);

        next.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "the stream that joined after the re-arming carries the next lead");
        next.Lead.Received.Should().Be(Sound.CueFrame, "every frame of the next lead came from that stream, none taken by the lost lead");
        next.Cue.State.Should().Be(CueHit.HitState.Released);
        run.Cue.State.Should().Be(CueHit.HitState.Armed, "the re-arming replaced the lost attempt's hit before its frame, so the mixer never reached it");
        HitAt.Should().BeInRange(rearmedAt, nextHitAt, "the lost attempt's hit was due inside the span checked below");

        // From the re-arming to the next hit's end: one successful attempt, with nothing of the lost one's hit.
        float[] expected = OneAttemptOverSpeech(rearmedAt, nextHeardFrom);
        mixed.AsSpan(rearmedAt, expected.Length).SequenceEqual(expected).Should().BeTrue("one lead and its hit over speech, and no other hit");

        // Reached anyway, in the cycle holding its own first frame, the lost attempt's hit cannot commit its retired boundary,
        // so it adds nothing.
        float[] left = new float[Cycle];
        float[] right = new float[Cycle];
        run.Cue.MixInto(left, right, HitAt);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled, "the boundary of an attempt that ended refuses to commit");
        left.Should().AllBeEquivalentTo(0f, "a hit whose boundary refused adds no frame");
        right.Should().AllBeEquivalentTo(0f, "a hit whose boundary refused adds no frame");
    }

    [Fact]
    public void AnExactLeadAfterThePageWasProvenThenReplaced_ProvesTheLead_AndTheHitPlays()
    {
        // The page step proven once for the start: a page replaced after that is the page status's to degrade and recover,
        // and the hit's own cycle commits on the lead's proof.
        var status = new StatusLog();
        _ = _layer.Use(RecordingStatus.Create(status)).Shared(_ => new ApplicationPageWatch());
        FakeTimeProvider time = _clock.Time;
        ApplicationPageWatch pages = ServiceLookup.Get<ApplicationPageWatch>();
        var page = new StatusStep(IStatus.WebEnginePage, new PageEvidence());
        pages.Changed(1);
        var run = new WarmUpRun(_layer, page: page, beforeArming: () =>
        {
            time.Advance(TimeSpan.FromMilliseconds(1));
            pages.Ready(1, time.GetTimestamp());
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEnginePage, PartState.Up, "page 1 answered");
            StatusWatch.Observe([page]);
        });
        page.Proven.Should().BeTrue("the shown page answered after the attempt began");
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        _ = run.RenderThrough(HeardFrom);

        time.Advance(TimeSpan.FromMilliseconds(1));
        pages.Changed(2);
        pages.Ready(2, time.GetTimestamp());
        _ = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "the stream's samples are the lead's, exactly");
        run.Cue.State.Should().Be(CueHit.HitState.Released);
        run.Coordinator.IsCommitted.Should().BeTrue();
        page.Proven.Should().BeTrue();
    }

    [Fact]
    public void ARealSoundUnrelatedToTheLead_PlayedWhereTheLeadIsDue_IsMixedAsWithNoWarmUp_AndProvesNothing()
    {
        // Real audio, the hit's own samples, not the lead's, against the same input on the same kind of mixer with no warm-up
        // armed: any frame the warm-up changes is named, with what each mix and the source held there.
        long start = HeardFrom - 2_000;
        float[] left = Hit.Left.ToArray();
        float[] right = Hit.Right.ToArray();
        var run = new WarmUpRun(_layer);
        run.Register(new SamplesSource(start, left, right));
        float[] warmed = run.RenderThrough(HitAt + Hit.Frames);
        var plain = new MixerCore();
        _ = plain.Register(new SamplesSource(start, left, right));
        plain.QueueSpeech(Enumerable.Repeat(Speech, warmed.Length + (Cycle * 4)).ToArray());
        float[] baseline = Render(plain, warmed.Length);

        int differs = FirstDifference(warmed, baseline);
        int silentFrom = Array.FindIndex(left, value => value != 0f);
        int leadSilent = Math.Min(Sound.LeadLeft.IndexOfAnyExcept(0f), Sound.LeadRight.IndexOfAnyExcept(0f));

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Missing);
        run.Cue.State.Should().Be(CueHit.HitState.Cancelled);
        differs.Should().Be(
            -1,
            "the warm-up leaves unrelated audio as the plain mixer mixes it; first difference at frame {0} ({1} frames after the sound starts): warmed {2}, plain {3}, source {4}; the sound is silent for its first {5} frames, the lead for its first {6}",
            differs,
            differs - start,
            differs >= 0 ? warmed[differs] : 0f,
            differs >= 0 ? baseline[differs] : 0f,
            differs >= start && differs - start < left.Length ? left[differs - start] : 0f,
            silentFrom,
            leadSilent);
    }

    [Theory]
    [InlineData("healthy")]
    [InlineData("render-failure")]
    [InlineData("recording-drop")]
    [InlineData("render-failure-before-lead")]
    [InlineData("render-failure-hit-cycle")]
    public void AMixerFailureInTheCycleBeforeTheHits_ComparedWithTheSameRunHealthy_ReportsWhatTheCommitAndTheHitDid(string mixer)
    {
        // The same lead, page stream and second browser stream in every case. "render-failure": the second stream's callback
        // throws in the cycle before the hit's, a genuine failure of the mixer's render. "recording-drop": the main thread
        // drains the mixed audio once, in that cycle, after the recording's queue overflowed. "healthy": neither.
        // Production records the mixer's callback failures through its registered recorder; so does this run.
        // "render-failure-before-lead": the same failure after the attempt began but in a cycle before the page stream plays
        // any lead sample, every lead frame kept. "render-failure-hit-cycle": in the hit's own cycle, before its boundary.
        long failingCycle = mixer switch
        {
            "render-failure-before-lead" => (HeardFrom - 2_000 - (Cycle * 10)) / Cycle * Cycle,
            "render-failure-hit-cycle" => HitAt / Cycle * Cycle,
            _ => ((HitAt / Cycle) - 1) * Cycle,
        };
        var run = new WarmUpRun(_layer.RecordsCallbackFailures());
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        run.Register(new FailingSource(mixer.StartsWith("render-failure", StringComparison.Ordinal) ? failingCycle : -1));
        _ = run.RenderThrough(failingCycle);
        BrowserLeadIn.LeadStatus before = run.Lead.Status;
        long cyclesBefore = run.Cycles;
        var errors = new List<string>();
        if (string.Equals(mixer, "recording-drop", StringComparison.Ordinal))
        {
            run.Drain(DelegatingAudioSink.Create(static (_, _) => { }, static (_, _, _) => { }, static () => { }, errors.Add));
        }

        // Two cycles past the hit's end, so a hit played late shows as frames matching neither expectation.
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames + (Cycle * 2));

        CallbackFailure? failure = run.Failures.First;
        string hit = HitInMix(mixed, mixer.StartsWith("render-failure", StringComparison.Ordinal) ? failingCycle : -1);
        _output.WriteLine(
            $"mixer={mixer} failing-cycle-frame={failingCycle} hit-at={HitAt} lead-heard-from={HeardFrom} cycles-at-failure={cyclesBefore} lead-before={before} lead-after={run.Lead.Status} cue={run.Cue.State} committed={run.Coordinator.IsCommitted} hit={hit} failure-site={failure?.Site.ToString() ?? "none"} failure-expected={failure?.Expected.ToString() ?? "none"} failure-type={failure?.Exception.GetType().Name ?? "none"} failure=\"{failure?.Message ?? "none"}\" sink-errors={errors.Count}");
        switch (mixer)
        {
            case "healthy":
                failure.Should().BeNull();
                run.Coordinator.IsCommitted.Should().BeTrue("the healthy control commits");
                hit.Should().StartWith("hit ", "every frame from the hit's moment is the hit's sample plus speech, then speech alone");
                break;
            case "render-failure":
                failure.Should().NotBeNull();
                failure!.Exception.Should().BeOfType<InvalidOperationException>("a stream's callback failure is the render's own failure");
                failure.Expected.Should().BeFalse();
                run.Coordinator.IsCommitted.Should().BeFalse("a render failure before the hit withholds it (Check browser audio and mixer output independently)");
                hit.Should().StartWith("no-hit ", "every frame from the hit's moment is speech alone");
                break;
            case "render-failure-before-lead":
            case "render-failure-hit-cycle":
                failure.Should().NotBeNull();
                failure!.Exception.Should().BeOfType<InvalidOperationException>();
                failure.Expected.Should().BeFalse();
                break;
            default:
                failure.Should().NotBeNull("the overflowed queue is recorded once the main thread drains it");
                failure!.Exception.Should().BeOfType<AudioDeviceException>("a recording drop is told apart from a render failure by its type");
                failure.Message.Should().Contain("dropped");
                break;
        }
    }

    [Theory]
    [InlineData("healthy")]
    [InlineData("back-mid-hit")]
    [InlineData("back-after-hit")]
    [InlineData("ahead-mid-hit")]
    public void TheCycleAfterTheHitsRelease_StampedAgainAtTheHitsMoment_ComparedWithTheSameRunHealthy_ReportsHowOftenTheHitWasMixed(string stamp)
    {
        // The healthy run, and the same run with one cycle's host stamp off the sequence by whole cycles: "back-mid-hit", the
        // cycle right after the hit's own stamped at the hit's moment again; "back-after-hit", the first cycle after the hit's
        // last frame stamped at the hit's moment; "ahead-mid-hit", the cycle right after the hit's own stamped two cycles
        // ahead. The output's own samples, in order, are the test: the hit once, from its moment, exactly.
        long afterHit = (HitAt + Hit.Frames + Cycle - 1) / Cycle * Cycle;
        (long frame, long to) = stamp switch
        {
            "back-mid-hit" => (HitAt + Cycle, HitAt),
            "back-after-hit" => (afterHit, HitAt),
            "ahead-mid-hit" => (HitAt + Cycle, HitAt + (Cycle * 3)),
            _ => (-1L, -1L),
        };
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        run.Stamped = at => at == frame ? MixerClock.Nanoseconds(to) - MixerClock.Nanoseconds(frame) : 0;

        float[] mixed = run.RenderThrough(afterHit + (Cycle * 3));

        // Exact expectations from the hit's moment: the hit once; its first cycle and then the whole hit from the next one.
        long again = HitAt + Cycle;
        int once = MatchingFrames(mixed, at => at - HitAt);
        int twice = MatchingFrames(mixed, at => at < again ? at - HitAt : at - again);
        int span = mixed.Length - (int)HitAt;
        int firstWrong = -1;
        for (int at = (int)HitAt; at < mixed.Length && firstWrong < 0; at++)
        {
            float expected = at - HitAt < Hit.Frames ? Hit.Left[(int)(at - HitAt)] + Speech : Speech;
            firstWrong = BitConverter.SingleToInt32Bits(mixed[at]) == BitConverter.SingleToInt32Bits(expected) ? -1 : at;
        }

        _output.WriteLine(
            $"stamp={stamp} hit-at={HitAt} hit-frames={Hit.Frames} stamped-frame={frame} stamped-as={to} cue={run.Cue.State} committed={run.Coordinator.IsCommitted} reanchors={run.Reanchors} frames={span} match-hit-once={once} match-first-cycle-twice={twice} first-wrong-frame={firstWrong}");
        run.Coordinator.IsCommitted.Should().BeTrue("every run commits once");
        run.Cue.State.Should().Be(CueHit.HitState.Released);
        once.Should().Be(span, "the hit plays once, from its moment, in output order to its last frame, however a later cycle is stamped (It cannot rewrite the startup event or play a second THUMP.)");
    }

    [Fact]
    public void AnotherStepLostAfterTheLeadIsProven_WithholdsTheHit()
    {
        var run = new WarmUpRun(_layer);
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        _ = run.RenderThrough(HitAt - Cycle);
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven);

        run.Graphics.ReportLost("the graphics process ended");
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Cue.State.Should().Be(CueHit.HitState.Cancelled, "current evidence is needed up to the final boundary");
        mixed.Skip((int)HitAt).Should().AllBeEquivalentTo(Speech, "the hit never entered the buffer");
    }

    [Fact]
    public void AWholeLeadWhoseLastFramesArriveInTheHitsOwnCycle_ProvesThere_AndTheDeadlinesBoundaryCommitsTheStartWhole()
    {
        // The stream carries the lead exactly as it is due, and the cycle that holds the hit's first frame starts 10 frames
        // before it: the lead's last 10 frames arrive, prove it and are heard in that cycle, before it decides the boundary.
        var run = new WarmUpRun(_layer, degraded: true)
        {
            CycleFrames = static frame => frame < HitAt - 10 && frame + Cycle > HitAt - 10 ? (int)(HitAt - 10 - frame) : Cycle,
        };
        _ = run.PageStream(startFrame: HeardFrom);
        _ = run.RenderThrough(HitAt - 10);
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Arriving, "the lead's last frames have not arrived yet");
        run.Coordinator.IsCommitted.Should().BeFalse();

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        HeardTheLeadThenTheHit(run, mixed);
        run.Coordinator.Publish().Should().BeTrue();
        run.Coordinator.Online!.Value.Degraded.Should().BeEmpty("a complete, correctly played lead counts through the final audio decision");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProvenLeadWhoseHeldTailTheOutputSkipsBeforeTheHit_IsLost_SoAnOrdinaryBoundaryWithholdsTheHit_AndTheDeadlinesCommitsDegraded(bool degraded)
    {
        // The stream carries the lead 2,000 frames early: the whole lead has arrived, and is proven, while its last 2,000 frames
        // are still held. The output then skips one cycle, 960 frames before the hit's: the held tail can no longer be heard as
        // planned.
        var run = new WarmUpRun(_layer, degraded: degraded);
        _ = run.PageStream(startFrame: HeardFrom - 2_000);
        _ = run.RenderThrough(HitAt - 1_440);
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven, "the whole lead arrived");

        run.SkipFrames(Cycle);
        float[] mixed = run.RenderThrough(HitAt + Hit.Frames);

        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Misaligned, "the held tail was not heard as planned, so the proof is lost");
        mixed.AsSpan((int)(HitAt - 1_440 + Cycle), 1_440 - Cycle).ToArray().Should().AllBeEquivalentTo(Speech, "nothing of the lost lead's tail is heard after the skip");
        if (!degraded)
        {
            run.Cue.State.Should().Be(CueHit.HitState.Cancelled, "an ordinary boundary needs the browser audio step's proof");
            run.Coordinator.IsCommitted.Should().BeFalse();
            mixed.Skip((int)HitAt).Should().AllBeEquivalentTo(Speech, "no hit");
            return;
        }

        run.Cue.State.Should().Be(CueHit.HitState.Released, "the deadline's boundary commits with every mandatory step proven");
        float[] hit = Hit.Left.ToArray().Select(value => value + Speech).ToArray();
        mixed.AsSpan((int)HitAt, hit.Length).SequenceEqual(hit).Should().BeTrue("the hit is heard from its first frame");

        // A report after the commit, such as a late callback proving the lead again, changes nothing that went online.
        run.Browser.ReportReady();
        run.Coordinator.Publish().Should().BeTrue();
        OnlineEvent online = run.Coordinator.Online!.Value;
        online.Degraded.Should().Equal(["browser audio"], "only the browser audio step went online unproven");
        online.Evidence[online.Steps.ToList().IndexOf("browser audio")].Should().Be("unproven: the mixer's cycles skipped or repeated part of the browser's static and hum");
        online.Causes.Should().Equal([BrowserLeadIn.Misplaced], "the event keeps the loss as it was reported");
    }

    /// <summary>
    /// After a whole start, once the page's stream has left and speech and the hit are over, the mixer has nothing to play:
    /// more cycles than its queue holds, rendered while the main thread drains nothing (as CEF's shutdown holds it, Beta run
    /// 53131410556), queue nothing, so the final drain reports no dropped block and no failure.
    /// </summary>
    [Fact]
    public void AFinishedWarmUpWithNothingLeftToPlay_QueuesNoCycle_SoCyclesPastTheQueueBeforeTheLastDrainDropNothing()
    {
        _ = _layer.RecordsCallbackFailures();
        var run = new WarmUpRun(_layer);
        var log = new MixerHarness.SinkLog();
        IPlatformBrowserAudioSink sink = MixerHarness.LoggingSink.Create(log);
        LeadSource page = run.PageStream(startFrame: HeardFrom);
        float[] mixed = RenderDraining(run, sink, HitAt + Hit.Frames + (Cycle * 4));
        HeardTheLeadThenTheHit(run, mixed);
        run.Cue.Done.Should().BeTrue("the hit has been mixed to its last frame");
        run.Unregister(page);
        run.Drain(sink);
        log.Errors.Should().BeEmpty("the main thread drained the start as it played");
        int drained = log.Packets.Count;

        _ = run.RenderThrough(mixed.Length + (2 * 1024 * Cycle));
        run.Drain(sink);

        log.Errors.Should().BeEmpty("nothing was left to play, so nothing was queued to drop");
        run.Failures.First.Should().BeNull();
        log.Packets.Count.Should().Be(drained, "a cycle with nothing to play after the warm-up is silence, not a queued block");
    }

    /// <summary>
    /// The control: after the same whole start a stream still plays, and the same cycles rendered while the main thread
    /// drains nothing overflow the queue, so the final drain reports the dropped blocks as the audio failure.
    /// </summary>
    [Fact]
    public void AStreamStillPlayingAfterAFinishedWarmUp_CyclesPastTheQueueBeforeTheLastDrain_AreDroppedAndReported()
    {
        _ = _layer.RecordsCallbackFailures();
        var run = new WarmUpRun(_layer);
        var log = new MixerHarness.SinkLog();
        IPlatformBrowserAudioSink sink = MixerHarness.LoggingSink.Create(log);
        LeadSource page = run.PageStream(startFrame: HeardFrom);
        float[] mixed = RenderDraining(run, sink, HitAt + Hit.Frames + (Cycle * 4));
        HeardTheLeadThenTheHit(run, mixed);
        run.Unregister(page);
        run.Register(new LeadSource(0, int.MaxValue, -1, 0.25f));
        run.Drain(sink);
        log.Errors.Should().BeEmpty("the main thread drained the start as it played");

        _ = run.RenderThrough(mixed.Length + (2 * 1024 * Cycle));
        run.Drain(sink);

        log.Errors.Should().ContainSingle().Which.Should().EndWith("mixed audio blocks were dropped because the main thread fell behind.");
        run.Failures.First!.Site.ToString().Should().Be("MixedQueue");
    }

    /// <summary>
    /// Checks a run whose lead was proven and whose hit was released: every lead frame is the page's, heard at its planned
    /// frame over speech, and the hit follows the lead's last frame exactly.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="mixed">What it rendered.</param>
    internal static void HeardTheLeadThenTheHit(WarmUpRun run, float[] mixed)
    {
        run.Lead.Status.Should().Be(BrowserLeadIn.LeadStatus.Proven);
        run.Cue.State.Should().Be(CueHit.HitState.Released);
        run.Coordinator.IsCommitted.Should().BeTrue();
        run.Coordinator.Publish().Should().BeTrue();
        run.Coordinator.Online!.Value.Degraded.Should().BeEmpty("the lead was heard in full, so the start went online with every step");
        run.Coordinator.Online!.Value.Causes.Should().BeEmpty();
        float[] lead = Sound.LeadLeft.ToArray().Select(value => value + Speech).ToArray();
        float[] hit = Hit.Left.ToArray().Select(value => value + Speech).ToArray();
        mixed.AsSpan((int)HeardFrom, lead.Length).SequenceEqual(lead).Should().BeTrue("every lead frame is the page's, heard at its planned frame");
        mixed.AsSpan((int)HitAt, hit.Length).SequenceEqual(hit).Should().BeTrue("the hit follows the lead's last frame exactly, with no gap or overlap");
    }

    /// <summary>
    /// From a frame to the end of an attempt's hit, the mix of one successful attempt: speech, with the attempt's lead at its
    /// planned frames and then its hit added, nothing else.
    /// </summary>
    /// <param name="from">The first frame of the mix it gives.</param>
    /// <param name="heardFrom">The frame the attempt's lead is heard from.</param>
    /// <returns>The mix from that frame to the end of the attempt's hit.</returns>
    internal static float[] OneAttemptOverSpeech(int from, int heardFrom)
    {
        int hitAt = heardFrom + Sound.CueFrame;
        float[] expected = new float[hitAt + Hit.Frames - from];
        Array.Fill(expected, Speech);
        for (int frame = heardFrom; frame < hitAt; frame++)
        {
            expected[frame - from] = Sound.LeadLeft[frame - heardFrom] + Speech;
        }

        for (int frame = hitAt; frame < hitAt + Hit.Frames; frame++)
        {
            expected[frame - from] = Hit.Left[frame - hitAt] + Speech;
        }

        return expected;
    }

    /// <summary>
    /// Renders the run through <paramref name="endFrame"/> a second of cycles at a time, draining the mixer after each as the
    /// main thread does, so nothing is dropped on the way.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="sink">The sink each drain hands the blocks to.</param>
    /// <param name="endFrame">The frame rendered through.</param>
    /// <returns>What the run rendered.</returns>
    private static float[] RenderDraining(WarmUpRun run, IPlatformBrowserAudioSink sink, long endFrame)
    {
        float[] mixed = run.Mixed;
        while (mixed.Length < endFrame)
        {
            mixed = run.RenderThrough(Math.Min(endFrame, mixed.Length + (100 * Cycle)));
            run.Drain(sink);
        }

        return mixed;
    }

    // Frames from the hit's moment whose sample is exactly speech plus the hit's frame the map names (speech alone off the hit).
    private static int MatchingFrames(float[] mixed, Func<long, long> hitFrame)
    {
        int matching = 0;
        for (int frame = (int)HitAt; frame < mixed.Length; frame++)
        {
            long offset = hitFrame(frame);
            float expected = offset >= 0 && offset < Hit.Frames ? Hit.Left[(int)offset] + Speech : Speech;
            matching += BitConverter.SingleToInt32Bits(mixed[frame]) == BitConverter.SingleToInt32Bits(expected) ? 1 : 0;
        }

        return matching;
    }

    // From the hit's moment to the end of the mix, each frame against the two exact expectations: the hit's sample plus speech
    // over the hit's frames and speech after them ("hit"), or speech alone throughout ("no-hit"). The failed cycle, cleared and
    // then left by the throw before any speech or hit, is expected silent in both and counted apart. A frame where the two
    // expectations are the same sample proves neither; "neither" names the first frame that matches no expectation.
    private static string HitInMix(float[] mixed, long failedCycle)
    {
        int speechBits = BitConverter.SingleToInt32Bits(Speech);
        bool asHit = true;
        bool asNone = true;
        int telling = 0;
        int failedSilent = 0;
        int failedFrames = 0;
        int mismatch = -1;
        for (int frame = (int)HitAt; frame < mixed.Length; frame++)
        {
            int actual = BitConverter.SingleToInt32Bits(mixed[frame]);
            if (failedCycle >= 0 && frame >= failedCycle && frame < failedCycle + Cycle)
            {
                failedFrames++;
                failedSilent += actual == 0 ? 1 : 0;
                continue;
            }

            int offset = frame - (int)HitAt;
            int hitBits = offset < Hit.Frames ? BitConverter.SingleToInt32Bits(Hit.Left[offset] + Speech) : speechBits;
            telling += hitBits != speechBits ? 1 : 0;
            asHit &= actual == hitBits;
            asNone &= actual == speechBits;
            if (mismatch < 0 && actual != hitBits && actual != speechBits)
            {
                mismatch = frame;
            }
        }

        string verdict = (asHit, asNone, telling) switch
        {
            (_, _, 0) => "indistinguishable",
            (true, false, _) => "hit",
            (false, true, _) => "no-hit",
            _ => "neither",
        };
        string unmatched = string.Empty;
        if (mismatch >= 0)
        {
            float hitSample = mismatch - HitAt < Hit.Frames ? Hit.Left[(int)(mismatch - HitAt)] : 0f;
            unmatched = string.Create(CultureInfo.InvariantCulture, $" actual={mixed[mismatch]} hit-sample={hitSample}");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{verdict} telling-frames={telling} failed-cycle-frames={failedFrames} failed-cycle-silent={failedSilent} first-unmatched={mismatch}{unmatched}");
    }

    // Up to 15 microseconds either way (under a frame), plus a drift of a microsecond per thousand frames; the first stamp exact.
    private static long Jittered(long frame)
    {
        if (frame == 0)
        {
            return 0;
        }

        if (frame % 3 == 0)
        {
            return 15_000;
        }

        return frame % 5 == 0 ? -12_000 : frame / 1_000;
    }

    // The plain mixer rendered cycle by cycle from frame 0 on the same clock as a warm-up run.
    private static float[] Render(MixerCore mixer, int frames)
    {
        var mixed = new List<float>(frames);
        var left = new float[Cycle];
        var right = new float[Cycle];
        while (mixed.Count < frames)
        {
            mixer.RenderCycle(left, right, MixerClock.Nanoseconds(mixed.Count));
            mixed.AddRange(left);
        }

        return [.. mixed];
    }

    private static int FirstDifference(float[] one, float[] other)
    {
        for (int frame = 0; frame < Math.Min(one.Length, other.Length); frame++)
        {
            // Bit for bit: a sample the warm-up changes at all is a difference.
            if (BitConverter.SingleToInt32Bits(one[frame]) != BitConverter.SingleToInt32Bits(other[frame]))
            {
                return frame;
            }
        }

        return -1;
    }

    private static void HeardExactly(WarmUpRun run)
    {
        _ = run.PageStream(startFrame: HeardFrom - 2_000);

        float[] mixed = run.RenderThrough(HitAt + Hit.Frames + Cycle);

        HeardTheLeadThenTheHit(run, mixed);
        mixed[(int)(HeardFrom - 1_000)].Should().Be(Speech, "the page's frames are taken out of the mix when they arrive, and heard only when due");
    }

    /// <summary>A source that plays the lead on both channels exactly as the page does, from a frame on, then its own other sound.</summary>
    // As a browser stream, it plays its own samples in order from the first cycle that pulls it, whatever each cycle's
    // host moment says.
    internal sealed class LeadSource(long startFrame, int mutedFromLeadFrame, int corruptLeadFrame, float afterLead = 0f) : IMixerSource
    {
        private long? _next;

        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = _next ?? MixerClock.Frame(hostNanoseconds);
            _next = first + left.Length;
            for (int frame = 0; frame < left.Length; frame++)
            {
                long index = first + frame - startFrame;
                if (index >= 0 && index < Sound.CueFrame && index < mutedFromLeadFrame)
                {
                    float corrupt = index == corruptLeadFrame ? 1f / 1024 : 0f;
                    left[frame] += Sound.LeadLeft[(int)index] + corrupt;
                    right[frame] += Sound.LeadRight[(int)index] + corrupt;
                }
                else if (index >= Sound.CueFrame)
                {
                    left[frame] += afterLead;
                    right[frame] += afterLead;
                }
            }
        }
    }

    /// <summary>
    /// One attempt's warm-up: a coordinator with graphics and browser audio, the mixer armed, speech playing. Its cycles are
    /// <see cref="Cycle"/> frames rendered straight into the mixer unless a test gives each cycle's length and its output
    /// path (the macOS mixer tests run it through the Core Audio cycle).
    /// </summary>
    internal sealed class WarmUpRun
    {
        private readonly MixerCore _mixer = new();
        private readonly List<float> _mixed = [];
        private readonly EvidenceStep _graphics = new("graphics");
        private readonly EvidenceStep _browser;
        private readonly int _bound;

        internal WarmUpRun(TestLayer layer, bool oldPageBeforeArming = false, IStartupStep? page = null, Action? beforeArming = null, int bound = Bound, bool degraded = false)
        {
            _bound = bound;

            // Registered, as production registers the start's steps, so the coordinator finds the plan's own; degraded, with
            // production's permission for the browser audio step to start degraded, and the boundary the deadline arms.
            _browser = degraded ? new PermittedEvidenceStep("browser audio") : new EvidenceStep("browser audio");
            _ = layer.Add<IStartupStep>(_graphics).Add<IStartupStep>(_browser);
            if (degraded)
            {
                _ = layer.Add(new StartupCoordinator.DegradedPermission(typeof(PermittedEvidenceStep), [.. BrowserAudioStep.LossDescriptions]));
            }

            if (page is not null)
            {
                _ = layer.Add(page);
            }

            if (oldPageBeforeArming)
            {
                _ = _mixer.Register(new LeadSource(HeardFrom - 2_000, int.MaxValue, -1));
            }

            Coordinator = StartupCoordinator.Create(Guid.Empty, static _ => null);
            _ = Coordinator.BeginAttempt(CancellationToken.None);
            _graphics.Evidence!.ReportReady();
            beforeArming?.Invoke();
            StartupCoordinator.Boundary boundary = degraded
                ? Coordinator.ArmDegradedBoundary(MixerClock.Nanoseconds(HitAt), OnScreenAnimation.Drawn)
                : Coordinator.ArmBoundary(MixerClock.Nanoseconds(HitAt), OnScreenAnimation.Drawn);
            Lead = new BrowserLeadIn(Sound.LeadLeft, Sound.LeadRight, HeardFrom, _bound, _mixer.NextRegistration(), _browser.Evidence!);
            Cue = new CueHit(Hit, HitAt, boundary);
            _mixer.BeginWarmUp(Lead, Cue);
            _mixer.QueueSpeech(Enumerable.Repeat(Speech, (int)(HitAt + Hit.Frames + (Cycle * 4))).ToArray());
        }

        internal StartupCoordinator Coordinator { get; }

        internal BrowserLeadIn Lead { get; }

        internal CueHit Cue { get; }

        internal IStartupEvidence Graphics => _graphics.Evidence!;

        internal IStartupEvidence Browser => _browser.Evidence!;

        internal float[] Mixed => [.. _mixed];

        internal CallbackFailures Failures => _mixer.Failures;

        internal long Cycles => _mixer.Cycles;

        internal int Reanchors => _mixer.Reanchors;

        /// <summary>Gets or sets what each cycle's host moment is off by, in nanoseconds, from the cycle's frame (its stamp's jitter).</summary>
        internal Func<long, long> Stamped { get; set; } = static _ => 0;

        internal long CaptureLag { get; init; }

        /// <summary>Gets how many frames the cycle that starts at a heard frame holds; <see cref="Cycle"/> unless given.</summary>
        internal Func<long, int> CycleFrames { get; init; } = static _ => Cycle;

        /// <summary>
        /// Gets the output path that renders one cycle into the mixer, given the cycle's first heard frame; unless given, the
        /// mixer's own render with the stamps above.
        /// </summary>
        internal Action<MixerCore, float[], float[], long>? Output { get; init; }

        internal long LargestPlacementGap => _mixer.LargestPlacementGap;

        internal long LargestHostJump => _mixer.LargestHostJump;

        internal long LargestDrift => _mixer.LargestDrift;

        internal LeadSource PageStream(long startFrame, int mutedFromLeadFrame = int.MaxValue, int corruptLeadFrame = -1, float afterLead = 0f)
        {
            var page = new LeadSource(startFrame, mutedFromLeadFrame, corruptLeadFrame, afterLead);
            _ = _mixer.Register(page);
            return page;
        }

        internal void SkipFrames(int frames) => _mixed.AddRange(new float[frames]);

        /// <summary>
        /// Arms the next attempt's warm-up as the start's retry does: a new attempt with its graphics proven, a lead heard from
        /// <paramref name="heardFrom"/> that only a stream joining from now on can carry, and speech queued on through its hit.
        /// </summary>
        /// <param name="heardFrom">The frame of the mixer's clock the next lead is heard from.</param>
        /// <returns>The next attempt's lead and hit.</returns>
        internal Attempt Rearm(long heardFrom)
        {
            _ = Coordinator.BeginAttempt(CancellationToken.None);
            _graphics.Evidence!.ReportReady();
            long hitAt = heardFrom + Sound.CueFrame;
            StartupCoordinator.Boundary boundary = Coordinator.ArmBoundary(MixerClock.Nanoseconds(hitAt), OnScreenAnimation.Drawn);
            var lead = new BrowserLeadIn(Sound.LeadLeft, Sound.LeadRight, heardFrom, _bound, _mixer.NextRegistration(), _browser.Evidence!);
            var cue = new CueHit(Hit, hitAt, boundary);
            _mixer.BeginWarmUp(lead, cue);
            _mixer.QueueSpeech(Enumerable.Repeat(Speech, (int)(hitAt + Hit.Frames + (Cycle * 4) - _mixed.Count)).ToArray());
            return new Attempt(lead, cue);
        }

        internal void Register(IMixerSource source) => _ = _mixer.Register(source);

        internal void Drain(IPlatformBrowserAudioSink sink) => _mixer.DrainTo(sink);

        internal void Unregister(IMixerSource page) => _mixer.Unregister(page);

        internal float[] RenderThrough(long endFrame)
        {
            while (_mixed.Count < endFrame)
            {
                int frames = CycleFrames(_mixed.Count);
                var left = new float[frames];
                var right = new float[frames];
                if (Output is { } output)
                {
                    output(_mixer, left, right, _mixed.Count);
                }
                else
                {
                    long timestamp = MixerClock.Nanoseconds(_mixed.Count);
                    long host = timestamp + Stamped(_mixed.Count);
                    long capture = CaptureLag == 0 ? host : timestamp - CaptureLag;
                    _mixer.RenderCycle(left, right, host, capture, capture);
                }

                _mixed.AddRange(left);
            }

            return [.. _mixed];
        }
    }

    /// <summary>One attempt's lead and hit, as <see cref="WarmUpRun.Rearm"/> arms them.</summary>
    /// <param name="Lead">The attempt's lead.</param>
    /// <param name="Cue">The attempt's hit.</param>
    internal sealed record Attempt(BrowserLeadIn Lead, CueHit Cue);

    /// <summary>A browser stream whose frames are a function of the mixer's clock.</summary>
    private sealed class SignalSource(Func<long, float> signal) : IMixerSource
    {
        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = MixerClock.Frame(hostNanoseconds);
            for (int frame = 0; frame < left.Length; frame++)
            {
                float value = signal(first + frame);
                left[frame] += value;
                right[frame] += value;
            }
        }
    }

    /// <summary>A browser stream playing given samples from a frame on, then silence.</summary>
    /// <summary>A browser stream that plays nothing, and whose callback throws in the cycle holding <paramref name="failingFrame"/>.</summary>
    private sealed class FailingSource(long failingFrame) : IMixerSource
    {
        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = MixerClock.Frame(hostNanoseconds);
            if (failingFrame >= first && failingFrame < first + left.Length)
            {
                throw new InvalidOperationException("a browser stream's callback failed");
            }
        }
    }

    private sealed class SamplesSource(long startFrame, float[] leftSamples, float[] rightSamples) : IMixerSource
    {
        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = MixerClock.Frame(hostNanoseconds);
            for (int frame = 0; frame < left.Length; frame++)
            {
                long index = first + frame - startFrame;
                if (index >= 0 && index < leftSamples.Length)
                {
                    left[frame] += leftSamples[index];
                    right[frame] += rightSamples[index];
                }
            }
        }
    }

    /// <summary>Another stream: the lead's first frames exactly, from a frame on, then other sound on both channels.</summary>
    private sealed class PrefixSource(long startFrame, int matching, float after) : IMixerSource
    {
        public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
        {
            long first = MixerClock.Frame(hostNanoseconds);
            for (int frame = 0; frame < left.Length; frame++)
            {
                long index = first + frame - startFrame;
                if (index >= 0)
                {
                    left[frame] += index < matching ? Sound.LeadLeft[(int)index] : after;
                    right[frame] += index < matching ? Sound.LeadRight[(int)index] : after;
                }
            }
        }
    }

    /// <summary>A registered step that keeps its evidence handle for the test to report through.</summary>
    private class EvidenceStep(string name) : IStartupStep
    {
        public string Name { get; } = name;

        public string Proof => Name + "'s evidence";

        public Type? Source => null;

        internal IStartupEvidence? Evidence { get; private set; }

        public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
        {
            Evidence = evidence;
            return Task.CompletedTask;
        }
    }

    /// <summary>The browser audio step of a degraded run: the one step of its type, which the run's registration permits to start degraded.</summary>
    private sealed class PermittedEvidenceStep(string name) : EvidenceStep(name);
}
