// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.Desktop.Startup;

/// <summary>
/// The start's one owner for a desktop run: it makes the coordinator from the start steps the assemblies registered, begins
/// the attempt, reads the status parts on each pass of the main loop, plans the finish once every status step is proven,
/// has the page play the warm-up's lead at its due moment, cancels the attempt the moment any step is lost, and, once the
/// boundary committed, writes the start's end to the timeline, once. The steps are got from the lookup where they are used.
/// Main thread.
/// </summary>
internal sealed class StartupOwner : IDisposable
{
    /// <summary>
    /// How early the page's lead may reach the mixer before its due frame. Send the command at the start of
    /// this window so a slow browser pump does not consume the time needed to deliver the first samples.
    /// </summary>
    internal const int LeadArrivalBoundFrames = MixerCore.SampleRate / 5;

    // The coordinator's waiting text once every step is proven and the boundary is armed.
    private const string FinalBoundary = "the final boundary";
    private const string FinalAnimation = "the final animation";

    private readonly StartupCoordinator _coordinator;
    private readonly CancellationTokenSource _attempt = new();
    private readonly Guid _execution;
    private readonly TimeSpan? _limit;
    private long _begunAt;
    private bool _timedOut;
    private FinishPlan? _plan;
    private BrowserLeadIn? _leadIn;
    private bool _commanded;
    private bool _preparing;
    private int _prepared;
    private long _eligibleFrom;
    private bool _cancelled;
    private bool _published;
    private string? _waitingFor;
    private StartupCoordinator.Boundary? _boundary;
    private BrowserLeadIn.LeadStatus? _leadStatus;
    private long _leadStream = -1;
    private long _leadSound = -1;
    private long _leadLate = -1;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupOwner"/> class: the process's one owner, made by the composition,
    /// with its coordinator over the registered start steps, frozen from here on, held to itself. Production gives the start
    /// no time limit: how long a start may take before it names its missing check and stays offline is not yet decided, so
    /// no duration is fixed here.
    /// </summary>
    internal StartupOwner()
        : this(limit: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupOwner"/> class with a time limit on its attempt, from its
    /// <see cref="Begin"/> on the run's clock: once it passes with the start neither online nor lost, the attempt is cancelled,
    /// the end names the check the start still lacked (cause <c>timeout</c>) and the start stays offline. A commit decided
    /// before the cancellation keeps the start online: the coordinator lets exactly one of them win.
    /// </summary>
    /// <param name="limit">The limit; null for none.</param>
    internal StartupOwner(TimeSpan? limit)
    {
        if (limit is { } given && given <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "A start's time limit must be greater than zero.");
        }

        _limit = limit;
        _execution = ServiceLookup.Get<IRandomGenerator>().NewGuid();
        _coordinator = StartupCoordinator.Create(_execution);
    }

    /// <summary>Gets a value indicating whether the start's transition is committed: the hit's cycle decided it, published or not.</summary>
    internal bool Committed => _coordinator.IsCommitted;

    /// <inheritdoc />
    public void Dispose()
    {
        // The run can end between the hit's cycle committing and the loop's next pass: the committed transition is still the
        // start's one event, published now with its own moment.
        if (!_published && _coordinator.Publish())
        {
            _published = true;
            ReportOnline();
        }

        Cancel();
        _attempt.Dispose();
    }

    /// <summary>Begins the owner's attempt, starting the steps it was made over.</summary>
    /// <returns>The owner.</returns>
    internal StartupOwner Begin()
    {
        IReadOnlyList<IStartupStep> steps = ServiceLookup.All<IStartupStep>();
        if (!steps.OfType<BrowserAudioStep>().Any())
        {
            throw new InvalidOperationException("No browser audio step is registered: the start could never prove its warm-up.");
        }

        _begunAt = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _ = _coordinator.BeginAttempt(_attempt.Token);
        return this;
    }

    /// <summary>
    /// Tells <paramref name="online"/> the committed boundary's moment once the coordinator publishes it; at once when it
    /// already has. The owner's coordinator is its own: only the owner arms a boundary or publishes.
    /// </summary>
    /// <param name="online">Told the moment the start went Online.</param>
    internal void Follow(Action<long> online) => _coordinator.Follow(online);

    /// <summary>Main thread, once a pass of the run's loop.</summary>
    /// <param name="frames">The run's frames.</param>
    internal void Tick(DesktopFrames frames)
    {
        // Online, the owner's work is done; a lost attempt only keeps saying where its lead stands.
        if (_published)
        {
            return;
        }

        if (_cancelled)
        {
            ReportLead();
            return;
        }

        StatusStep[] status = [.. ServiceLookup.All<IStartupStep>().OfType<StatusStep>()];
        if (status.Length > 0)
        {
            StatusWatch.Observe(status);
        }

        ServiceLookup.All<IStartupStep>().OfType<MixerOutputStep>().FirstOrDefault()?.Observe();

        string? waitingFor = _coordinator.WaitingFor;
        Report(waitingFor);
        TimeOut();
        if (Ended(waitingFor))
        {
            return;
        }

        // Once every registered step but the browser's audio is proven, the page prepares the lead (the costly part: its
        // samples decoded, a running context and its output stream open). Only a prepared lead is planned, so the command to
        // start it costs nothing more.
        if (!_preparing && !_cancelled && Audio() is { } audio && _coordinator.AllProvenExcept(audio.Name))
        {
            Prepare();
        }

        if (_plan is null && !_cancelled && Volatile.Read(ref _prepared) != 0)
        {
            Plan(frames);
        }

        if (!_commanded && !_cancelled && _leadIn is { } lead && TimeToStart(lead, out long now))
        {
            _commanded = true;
            Line(string.Create(CultureInfo.InvariantCulture, $"lead state=commanded now-frame={now} heard-from={lead.HeardFrom}"));
            IStartupEvidence? evidence = AudioEvidence();
            ServiceLookup.Get<ILeadInPage>().Start(_execution, reason => evidence?.ReportLost(reason), _attempt.Token);
        }

        if (!_published && _coordinator.Publish())
        {
            _published = true;
            ReportOnline();
        }
    }

    // The step a coordinator's waiting text names, without the reason it may give in brackets.
    private static string Named(string? waitingFor) =>
        waitingFor is null ? "online" : waitingFor.Split(" (", 2, StringSplitOptions.None)[0];

    private static void Line(string text) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"startup owner {text} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));

    private static bool TimeToStart(BrowserLeadIn lead, out long now)
    {
        now = ServiceLookup.Get<MixerCore>().FrameAt(FrameClock.Nanoseconds(ServiceLookup.Get<TimeProvider>().GetTimestamp()));
        return now >= lead.HeardFrom - LeadArrivalBoundFrames;
    }

    private static double Milliseconds(long nanoseconds) => nanoseconds == long.MaxValue ? double.PositiveInfinity : nanoseconds / 1_000_000.0;

    private static BrowserAudioStep? Audio() => ServiceLookup.All<IStartupStep>().OfType<BrowserAudioStep>().FirstOrDefault();

    // The browser audio step's evidence for the current attempt, which only the owner's coordinator hands out.
    private IStartupEvidence? AudioEvidence() => Audio() is { } audio ? _coordinator.EvidenceOf(audio.Name) : null;

    // Writes what the start waits for and where the lead stands whenever either changes, so a start that never goes online
    // names the check it lacks.
    private void Report(string? waitingFor)
    {
        if (!string.Equals(waitingFor, _waitingFor, StringComparison.Ordinal))
        {
            _waitingFor = waitingFor;
            Line($"waiting=\"{Named(waitingFor)}\"");
        }

        ReportLead();
    }

    // The committed transition, once: the attempt, and the boundary's moment the hit's cycle decided at, as a frame of the
    // mixer's sequence and in host nanoseconds, with the lead's evidence as it stood.
    private void ReportOnline()
    {
        long at = _boundary!.AtNanoseconds;
        OnlineEvent online = _coordinator.Online ?? throw new InvalidOperationException("The start is online with no published event.");
        string evidence = string.Join("; ", online.Steps.Zip(online.Evidence, static (step, proof) => $"{step}: {proof}"));
        StartupCoordinator.Boundary boundary = _boundary!;
        long transition = ServiceLookup.Get<IRunClock>().MillisecondsAt(FrameClock.Timestamp(at));
        Line(string.Create(CultureInfo.InvariantCulture, $"online attempt={online.Attempt} boundary-frame={MixerClock.Frame(at)} boundary-ns={at} transition-ms={transition} animation-turn-shown={(boundary.AnimationTurnShown ? "true" : "false")} animation-behind-ms={Milliseconds(boundary.AnimationBehindNanoseconds):F1} animation-allowed-ms={Milliseconds(boundary.AnimationAllowedNanoseconds):F1} animation-longest-gap-ms={Milliseconds(boundary.AnimationLongestGapNanoseconds):F1} lead-received={_leadIn?.Received} lead-status={_leadIn?.Status} run={online.Run} evidence=\"{evidence}\""));
    }

    private void ReportLead()
    {
        if (_leadIn is { } lead && (lead.Status != _leadStatus || lead.FirstStream != _leadStream || lead.FirstSound != _leadSound || lead.LateLead != _leadLate))
        {
            _leadStatus = lead.Status;
            _leadStream = lead.FirstStream;
            _leadSound = lead.FirstSound;
            _leadLate = lead.LateLead;
            Line(string.Create(CultureInfo.InvariantCulture, $"lead status={lead.Status} received={lead.Received} first-stream={lead.FirstStream} first-frame={lead.FirstArrived} first-sound={lead.FirstSound} first-sound-exact={lead.FirstSoundExact} late-lead={lead.LateLead} heard-from={lead.HeardFrom} misaligned-by={lead.MisalignedBy} cycle-frames={lead.MisalignedCycleFrames} reanchors={ServiceLookup.Get<MixerCore>().Reanchors} largest-drift={ServiceLookup.Get<MixerCore>().LargestDrift} host-jump={ServiceLookup.Get<MixerCore>().LargestHostJump} sample-jump={ServiceLookup.Get<MixerCore>().LargestPlacementGap}"));
        }
    }

    // A loss, or a boundary decided without a commit (a step unproven at the hit's cycle, or the cycle missed), ends this
    // attempt for good: its cause is named, before the cancellation marks every step lost, and the attempt is cancelled.
    private bool Ended(string? waitingFor)
    {
        bool refused = _boundary is { IsRefused: true };
        if (_cancelled || !(_coordinator.IsLost || refused))
        {
            return false;
        }

        // Only the step's name and the kind of end are written: a step's reason may carry an error's own text.
        bool animation = _boundary is { AnimationRefused: true };
        string step = animation ? FinalAnimation : Named(waitingFor);
        string cause = (refused, step) switch
        {
            (true, FinalAnimation) => string.Create(CultureInfo.InvariantCulture, $"{(_boundary!.AnimationTurnShown ? "animation-behind" : "animation-unfinished")} turn-shown={(_boundary.AnimationTurnShown ? "true" : "false")} behind-ms={Milliseconds(_boundary.AnimationBehindNanoseconds):F1} allowed-ms={Milliseconds(_boundary.AnimationAllowedNanoseconds):F1} longest-gap-ms={Milliseconds(_boundary.AnimationLongestGapNanoseconds):F1}"),
            (true, FinalBoundary) => "missed-mixer-cycle",
            (true, _) => "unproven-step",
            (false, _) when _timedOut => "timeout",
            (false, _) when _attempt.IsCancellationRequested => "cancelled",
            _ => "lost-step",
        };
        Line(string.Create(CultureInfo.InvariantCulture, $"attempt={_coordinator.Attempt} state={(refused ? "refused" : "lost")} cause={cause} step=\"{step}\" lead={_leadIn?.Status.ToString() ?? "unplanned"}"));
        Cancel();
        return true;
    }

    // Once the limit has passed with the start not committed, cancels the attempt: the coordinator then marks every step lost,
    // unless a commit won first, and the end (Ended) names the check the start was waiting for when the limit passed.
    private void TimeOut()
    {
        // A loss or a decided boundary already ends the attempt with its own cause.
        if (_timedOut || _limit is not { } limit || _coordinator.IsCommitted || _coordinator.IsLost || _boundary is { IsRefused: true }
            || ServiceLookup.Get<TimeProvider>().GetElapsedTime(_begunAt) < limit)
        {
            return;
        }

        _timedOut = true;
        _attempt.Cancel();
    }

    private void Plan(DesktopFrames frames)
    {
        // The plan leaves the page the arrival bound to start its lead: the earliest the lead may be due is that long from now.
        double from = frames.Seconds + ((double)LeadArrivalBoundFrames / MixerCore.SampleRate);
        StartupCoordinator.Boundary? boundary = null;

        // Only the mixer cycle that holds the hit decides the boundary; the jitter only reads what it decided.
        FinishPlan? plan = frames.PlanFinish(from, () => boundary is { IsCommitted: true });
        if (plan is not { } planned)
        {
            return;
        }

        IStartupEvidence evidence = AudioEvidence() ?? throw new InvalidOperationException("The browser audio step was not started.");
        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        HostSound sound = HostSound.Inviting;
        long heardFrom = mixer.FrameAt(planned.LeadAtNanoseconds);

        // The boundary is the hit's own first frame, from the same frame the hit is placed at, so the cycle that holds the
        // hit always holds the boundary.
        boundary = _coordinator.ArmBoundary(MixerClock.Nanoseconds(heardFrom + sound.CueFrame), frames.FinalAnimation(planned));
        _leadIn = new BrowserLeadIn(sound.LeadLeft, sound.LeadRight, heardFrom, LeadArrivalBoundFrames, _eligibleFrom, evidence);
        Audio()!.Planned(_leadIn);
        mixer.BeginWarmUp(_leadIn, new CueHit(sound.FromCue(), heardFrom + sound.CueFrame, boundary));
        _boundary = boundary;
        _plan = planned;
        Line(string.Create(CultureInfo.InvariantCulture, $"finish state=planned lead-at={planned.LeadAt:F3} jitter-at={planned.JitterAt:F3}"));
    }

    private void Prepare()
    {
        // Streams the page opens from here on may carry the lead; none opened before (an earlier page's) ever can.
        _preparing = true;
        _eligibleFrom = ServiceLookup.Get<MixerCore>().NextRegistration();
        Line("lead state=preparing");
        IStartupEvidence? evidence = AudioEvidence();
        ServiceLookup.Get<ILeadInPage>().Prepare(_execution, () => Volatile.Write(ref _prepared, 1), reason => evidence?.ReportLost(reason), _attempt.Token);
    }

    private void Cancel()
    {
        if (_cancelled)
        {
            return;
        }

        // The attempt is revoked at once, its lead kept out of the mix and the page's play released; none of it waits on the
        // page, whose release may never run.
        _cancelled = true;
        _attempt.Cancel();
        _leadIn?.Cancel();
        ServiceLookup.Get<ILeadInPage>().Release(_execution);
    }
}
