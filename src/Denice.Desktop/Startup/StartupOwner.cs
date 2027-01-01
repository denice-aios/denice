// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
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
/// has the page play the warm-up's lead at its due moment, cancels the attempt the moment a mandatory step is lost, and, once
/// the boundary committed, writes the start's end to the timeline, once. The start has a deadline on the run's clock, 45
/// seconds from the run's zero in production (#335). Where the registration permits the browser audio step to start
/// degraded, a failure of the page's Web Audio is handled apart from every mandatory step's: the first attempt's is followed
/// by one fresh attempt while one can still plan its own lead before the deadline's finish; after that the start goes on
/// without it, and its finish is planned in advance for the first shared keyframe at or after the deadline, where a complete,
/// correctly played lead still counts and otherwise every mandatory step must be proven for the start to go online degraded.
/// A final boundary that Denice Audio has not decided 200 ms after its scheduled handoff ends the start naming the stalled
/// output, its THUMP withheld. With no such permission, an attempt that loses its warm-up's lead because the mixer's cycles
/// skipped part of it is followed by one more attempt with fresh evidence, and the deadline cancels the attempt. Every
/// other end leaves the start offline naming its cause. The steps are got from the lookup where they are used. Main thread.
/// </summary>
internal sealed class StartupOwner : IDisposable
{
    /// <summary>
    /// How early the page's lead may reach the mixer before its due frame. Send the command at the start of
    /// this window so a slow browser pump does not consume the time needed to deliver the first samples.
    /// </summary>
    internal const int LeadArrivalBoundFrames = MixerCore.SampleRate / 5;

    /// <summary>The start's total deadline on the run's clock, from the run's zero and including the one fresh retry (#335).</summary>
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long after a final boundary's scheduled handoff the owner waits for Denice Audio's cycle that holds it before it
    /// names the stalled output and withholds the THUMP (#335). Only a stalled output waits it out: a start that commits in
    /// that cycle is not delayed by it.
    /// </summary>
    internal static readonly TimeSpan StallAllowance = TimeSpan.FromMilliseconds(200);

    // The coordinator's waiting text once every step is proven and the boundary is armed.
    private const string FinalBoundary = "the final boundary";
    private const string FinalAnimation = "the final animation";

    // The causes and lead state an end line names more than once.
    private const string LostStep = "lost-step";
    private const string MissedMixerCycle = "missed-mixer-cycle";
    private const string TimedOut = "timeout";
    private const string Unplanned = "unplanned";

    // The spacing of the frame clock's shared keyframes, on which the jitter lands.
    private const double SharedSpacing = OrbGraph.KeySeconds * OrbGraph.SharedEvery;

    private readonly StartupCoordinator _coordinator;
    private readonly List<CancellationTokenSource> _endedAttempts = [];

    // The deadline in whole milliseconds of the run's clock, which counts whole milliseconds.
    private readonly long _deadlineMilliseconds;
    private CancellationTokenSource _attempt = new();
    private Guid _pageExecution;
    private bool _pageReleased;
    private bool _retried;
    private long _deadlineAt;
    private bool _timedOut;
    private bool _stalled;
    private bool _deadlinePlan;
    private bool _audioGivenUp;
    private bool _audioLossNoted;

    // The lines that end an attempt whose deadline finish cannot be met, written at the deadline.
    private string[]? _impossible;
    private FinishPlan? _plan;
    private BrowserLeadIn? _leadIn;
    private bool _commanded;
    private bool _preparing;
    private StrongBox<int> _prepared = new();
    private long _eligibleFrom;
    private bool _cancelled;
    private bool _published;
    private bool _closed;
    private string? _waitingFor;
    private StartupCoordinator.Boundary? _boundary;
    private BrowserLeadIn.LeadStatus? _leadStatus;
    private long _leadStream = -1;
    private long _leadSound = -1;
    private long _leadLate = -1;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupOwner"/> class: the process's one owner, made by the composition,
    /// with its coordinator over the registered start steps, frozen from here on, held to itself, and the start's
    /// <see cref="Deadline"/> of 45 seconds on the run's clock.
    /// </summary>
    internal StartupOwner()
        : this(Deadline)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupOwner"/> class with a deadline from the run's zero on the run's
    /// clock (<see cref="IRunClock"/>). Where the registration permits the browser audio step to start degraded, the start's
    /// finish is planned in advance for the first shared keyframe at or after the deadline and its boundary decides the start;
    /// otherwise, once the deadline passes with the start neither online nor lost, the attempt is cancelled, the end names the
    /// check the start still lacked (cause <c>timeout</c>) and the start stays offline. A commit decided before the
    /// cancellation keeps the start online: the coordinator lets exactly one of them win.
    /// </summary>
    /// <param name="deadline">The deadline, from the run's zero: production's <see cref="Deadline"/>, or a test's.</param>
    internal StartupOwner(TimeSpan deadline)
    {
        if (deadline <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(deadline), deadline, "A start's deadline must be greater than zero.");
        }

        _deadlineMilliseconds = (long)Math.Ceiling(deadline.TotalMilliseconds);

        // The run's identity stays the coordinator's for every attempt; the first attempt's page execution is the run's, and
        // a later attempt's is its own (the page refuses a released execution for good).
        Guid run = ServiceLookup.Get<IRandomGenerator>().NewGuid();
        _pageExecution = run;
        _coordinator = StartupCoordinator.Create(run, Missing, Announce);
    }

    /// <summary>Gets a value indicating whether the start's transition is committed: the hit's cycle decided it, published or not.</summary>
    internal bool Committed => _coordinator.IsCommitted;

    /// <inheritdoc />
    public void Dispose()
    {
        // The run's loop settles the start before it disposes the owner (Closing, at the loop's pace): this settles one the
        // loop left unsettled, never publishing ahead of the transition's moment.
        _ = Closing();
        Cancel();
        _attempt.Dispose();
        foreach (CancellationTokenSource ended in _endedAttempts)
        {
            ended.Dispose();
        }
    }

    /// <summary>
    /// Gets the first step the start needs that <paramref name="plan"/> lacks, in words: the browser's audio, the mixer's
    /// output, and a status step bound to its evidence source for each status part a status step checks (<see cref="StatusStep.Parts"/>).
    /// </summary>
    /// <param name="plan">The plan's steps.</param>
    /// <returns>What the plan lacks, such as "the 'mixer output' step", or <see langword="null"/> when it has them all.</returns>
    internal static string? Missing(IReadOnlyList<IStartupStep> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.OfType<BrowserAudioStep>().Any())
        {
            return Lacking(BrowserAudioStep.StepName);
        }

        if (!plan.OfType<MixerOutputStep>().Any())
        {
            return Lacking(MixerOutputStep.StepName);
        }

        foreach (string part in StatusStep.Parts)
        {
            StatusStep[] steps = [.. plan.OfType<StatusStep>().Where(step => string.Equals(step.Name, part, StringComparison.Ordinal))];
            if (steps.Length == 0)
            {
                return Lacking(part);
            }

            // A status step with no evidence source would be proven by the part's bare Up, so it does not count.
            if (!steps.Any(static step => step.Source is not null))
            {
                return string.Create(CultureInfo.InvariantCulture, $"an evidence source for the '{part}' step");
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the lookup's clock's timestamp from which a final boundary scheduled for <paramref name="handoff"/> can no longer
    /// commit: <see cref="StallAllowance"/> after it. Its boundary refuses a cycle that decides it from then on, and the owner
    /// then names the stalled output.
    /// </summary>
    /// <param name="handoff">The clock's timestamp of the boundary's scheduled handoff.</param>
    /// <returns>The timestamp.</returns>
    internal static long CommitBefore(long handoff) =>
        checked(handoff + (long)((Int128)StallAllowance.Ticks * ServiceLookup.Get<TimeProvider>().TimestampFrequency / TimeSpan.TicksPerSecond));

    /// <summary>Begins the owner's attempt, starting the steps it was made over.</summary>
    /// <returns>The owner.</returns>
    internal StartupOwner Begin()
    {
        // The coordinator was made needing Missing's steps: it refuses an attempt whose steps lack one before any starts.
        _deadlineAt = DeadlineTimestamp();
        _ = _coordinator.BeginAttempt(_attempt.Token);
        return this;
    }

    /// <summary>
    /// Tells <paramref name="online"/> the committed boundary's moment once the coordinator publishes it; at once when it
    /// already has. The owner's coordinator is its own: only the owner arms a boundary or publishes.
    /// </summary>
    /// <param name="online">Told the moment the start went Online.</param>
    internal void Follow(Action<long> online) => _coordinator.Follow(online);

    /// <summary>
    /// Main thread, once the run's loop has ended, and again at the loop's own pace while it returns <see langword="true"/>:
    /// settles the start against the run's end. The attempt's cancellation decides the end against the hit's cycle
    /// atomically: the coordinator's cancellation either finds the commit made or marks every step lost, so no cycle commits
    /// after it. A committed start is still the one transition, published as a pass of the loop publishes it, at the first
    /// call at or after its moment and with the proof it committed with; anything else ends at once, with nothing written.
    /// </summary>
    /// <returns><see langword="true"/> while a committed transition waits for its moment.</returns>
    internal bool Closing()
    {
        if (!_closed)
        {
            _closed = true;
            _attempt.Cancel();
        }

        if (_coordinator.CommittedBoundary is { } winner && !Published(winner))
        {
            return true;
        }

        Cancel();
        return false;
    }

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

        // Decided early, in the cycle the mixer rendered ahead of its handoff: the outcome is announced on the startup clock
        // at the handoff, and nothing else of the start is observed, reported or done meanwhile.
        if (Pending(frames))
        {
            return;
        }

        StatusStep[] status = [.. ServiceLookup.All<IStartupStep>().OfType<StatusStep>()];
        if (status.Length > 0)
        {
            StatusWatch.Observe(status);
        }

        ServiceLookup.All<IStartupStep>().OfType<MixerOutputStep>().FirstOrDefault()?.Observe();

        // A decision can land on the audio thread at any point of the pass: read once after the waiting text, it holds the
        // pass back until its handoff, so a commit's waiting="online" is never written early.
        string? waitingFor = _coordinator.WaitingFor;
        if (Pending(frames))
        {
            return;
        }

        Report(waitingFor);
        Watch();
        TimeOut();
        if (Ended(waitingFor, frames))
        {
            return;
        }

        if (Pending(frames))
        {
            return;
        }

        Advance(frames);
        _ = Pending(frames);
    }

    // The step a coordinator's waiting text names, without the reason it may give in brackets.
    // The show's question at the jitter's mark: yes once the boundary committed. Pending only while Denice Audio's hit cycle
    // has not yet decided the boundary and its commit limit has not passed, so the logo holds its finished pose no longer than
    // the cutoff and never for a boundary with no limit. Otherwise no, and the mark loops on: refused, the output stalled, or
    // no boundary armed.
    private static bool? Release(StartupCoordinator.Boundary? boundary)
    {
        if (boundary is null || boundary.IsRefused || boundary.CommitBefore == long.MaxValue)
        {
            return false;
        }

        if (boundary.IsCommitted)
        {
            return true;
        }

        // A late turn: the scheduled cycle came with every result proven but the turn not yet on screen, so the boundary
        // waits, the hit held, and the logo holds its finished pose until a later cycle decides it.
        if (boundary.WaitingForTurn)
        {
            return null;
        }

        return ServiceLookup.Get<TimeProvider>().GetTimestamp() < boundary.CommitBefore ? null : false;
    }

    // The audio parts' state as the start went online, written before the event reaches any observer, so the THUMP, the orb's
    // first online frame and a diagnostics run already read it: Web Audio Down, with the event's evidence for it (unproven and
    // the loss's fixed description), when the start went online without it, otherwise Up on its lead's proof; Denice Audio Up on its committed proof, since no start goes online without
    // it. Called once, by the coordinator, under its publication.
    private static void Announce(OnlineEvent online)
    {
        IStatus status = ServiceLookup.Get<IStatus>();
        string webAudio = Evidence(online, BrowserAudioStep.StepName);
        if (online.Degraded.Contains(BrowserAudioStep.StepName, StringComparer.Ordinal))
        {
            status.Report(BrowserAudioStep.Part, PartState.Down, $"the start went online without it, {webAudio}");
        }
        else
        {
            status.Report(BrowserAudioStep.Part, PartState.Up, webAudio);
        }

        status.Report(MixerOutputStep.Part, PartState.Up, Evidence(online, MixerOutputStep.StepName));
        ServiceLookup.Get<MixerCore>().WatchFromOnline();
    }

    private static string Evidence(OnlineEvent online, string step) => online.Evidence[online.Steps.ToList().IndexOf(step)];

    private static string Lacking(string step) => string.Create(CultureInfo.InvariantCulture, $"the '{step}' step");

    private static string Named(string? waitingFor) =>
        waitingFor is null ? "online" : waitingFor.Split(" (", 2, StringSplitOptions.None)[0];

    // The wait's proof on the online line: none for a boundary that never waited, invalid for a wait that was not one unbroken
    // run of cycles, otherwise the frame just after the last cycle that found the turn still lacking.
    private static string WaitedThrough(StartupCoordinator.Boundary boundary)
    {
        if (!boundary.WaitedForTurn)
        {
            return "none";
        }

        if (!boundary.WaitContinuous)
        {
            return "invalid";
        }

        return MixerClock.Frame(boundary.WaitedThroughNanoseconds).ToString(CultureInfo.InvariantCulture);
    }

    private static void Line(string text) =>
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"startup owner {text} ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));

    private static bool TimeToStart(BrowserLeadIn lead, out long now)
    {
        now = ServiceLookup.Get<MixerCore>().FrameAt(FrameClock.Nanoseconds(ServiceLookup.Get<TimeProvider>().GetTimestamp()));
        return now >= lead.HeardFrom - LeadArrivalBoundFrames;
    }

    // Whether the startup clock has reached a boundary's moment on the mixer's clock.
    private static bool Reached(long atNanoseconds) => ServiceLookup.Get<TimeProvider>().GetTimestamp() >= FrameClock.Timestamp(atNanoseconds);

    private static double Milliseconds(long nanoseconds) => nanoseconds == long.MaxValue ? double.PositiveInfinity : nanoseconds / 1_000_000.0;

    private static BrowserAudioStep? Audio() => ServiceLookup.All<IStartupStep>().OfType<BrowserAudioStep>().FirstOrDefault();

    // TEMPORARY (#335, decided December 31, 2026, 4:01 PM): the specific cause a mandatory startup failure shows in the lower
    // left under "Denice couldn’t start", and the window title, by the end's cause and step; the log line keeps the end's own
    // words. The Diagnostic Agent replaces this temporary message once brain connectivity is available. A cancelled attempt,
    // or a step the start may go on without, shows nothing.
    private static FailureMessage? FailureShown(string cause, string step) => (cause, step) switch
    {
        ("cancelled", _) => null,
        (MissedMixerCycle, _) => new("Denice Audio missed the start’s audio cycle.", "Denice — Audio output missed the start’s cycle"),
        (_, MixerOutputStep.StepName) => new("Denice Audio didn’t respond.", "Denice — Audio output didn’t respond"),
        (_, FinalAnimation) => new("The startup animation didn’t finish in time.", "Denice — Startup animation didn’t finish in time"),
        (_, IStatus.WebEngineGraphics) => new("The graphics process didn’t respond.", "Denice — Graphics process didn’t respond"),
        (_, IStatus.WebEnginePage) => new("The application page didn’t respond.", "Denice — Application page didn’t respond"),
        (_, IStatus.WebServerApplication) => new("The application server didn’t respond.", "Denice — Application server didn’t respond"),
        (TimedOut, _) => new("Denice didn’t finish starting in time.", "Denice — Startup didn’t finish in time"),
        _ => null,
    };

    // The browser audio step's evidence for the current attempt, which only the owner's coordinator hands out.
    private IStartupEvidence? AudioEvidence() => Audio() is { } audio ? _coordinator.EvidenceOf(audio.Name) : null;

    // A committed start is published once the startup clock reaches its transition (Published); a refused boundary is let
    // through to its end at its own handoff; an attempt whose deadline finish cannot be met ends at the deadline, showing its
    // cause. Until then the outcome is pending.
    private bool Pending(DesktopFrames frames)
    {
        if (_coordinator.CommittedBoundary is { } winner)
        {
            _ = Published(winner);
            return true;
        }

        if (_impossible is { } ending)
        {
            if (ServiceLookup.Get<TimeProvider>().GetTimestamp() >= _deadlineAt)
            {
                _impossible = null;
                foreach (string line in ending)
                {
                    Line(line);
                }

                Cancel();
                if (FailureShown(TimedOut, FinalAnimation) is { } shown)
                {
                    frames.ShowStartupFailure(shown.Cause, shown.Title);
                }
            }

            return true;
        }

        return _boundary is { IsRefused: true } refused && !Reached(refused.AtNanoseconds);
    }

    // The one publication of a committed start, for the run's passes and its close alike: once the startup clock reaches the
    // winning boundary's transition (a commit decided after its handoff at once), the waiting text and the lead's state, then
    // the event, then the online line. False while the transition is still ahead.
    private bool Published(StartupCoordinator.Boundary winner)
    {
        if (!_published && Reached(winner.TransitionNanoseconds))
        {
            Report(waitingFor: null);
            if (_coordinator.Publish())
            {
                _published = true;
                ReportOnline(winner);
            }
        }

        return _published;
    }

    // Prepares the page's lead, plans the finish, the deadline's in advance, and commands a prepared lead when it is due.
    private void Advance(DesktopFrames frames)
    {
        // Once every registered step but the browser's audio is proven, the page prepares the lead (the costly part: its
        // samples decoded, a running context and its output stream open). Only a prepared lead is commanded, so the command
        // to start it costs nothing more.
        if (!_preparing && !_cancelled && !_audioGivenUp && Audio() is { } audio && _coordinator.AllProvenExcept(audio.Name))
        {
            Prepare();
        }

        bool prepared = Volatile.Read(ref _prepared.Value) != 0;

        // The deadline's finish is planned in advance, whatever is proven by then; before it, a prepared lead plans its own.
        if (_plan is null && !_cancelled)
        {
            if (DeadlineDue(frames))
            {
                PlanDeadline(frames);
            }
            else if (prepared && !_audioGivenUp)
            {
                Plan(frames);
            }
        }

        if (!_commanded && !_cancelled && !_audioGivenUp && prepared && _leadIn is { } lead && TimeToStart(lead, out long now))
        {
            _commanded = true;

            // A page prepared after its lead was due can no longer play the whole lead by the deadline's handoff: it is not
            // asked to, and the start goes on without it.
            if (_deadlinePlan && now > lead.HeardFrom)
            {
                Line(string.Create(CultureInfo.InvariantCulture, $"lead state=too-late now-frame={now} heard-from={lead.HeardFrom}"));
            }
            else
            {
                Line(string.Create(CultureInfo.InvariantCulture, $"lead state=commanded now-frame={now} heard-from={lead.HeardFrom}"));
                IStartupEvidence? evidence = AudioEvidence();
                ServiceLookup.Get<ILeadInPage>().Start(_pageExecution, reason => evidence?.ReportLost(reason), _attempt.Token);
            }
        }
    }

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

    // The committed transition, once: the attempt, the hit's first frame as it was released (the boundary's scheduled sample,
    // or after a late turn the first frame of the cycle that committed it), as a frame of the mixer's sequence and in host
    // nanoseconds, the event's transition on the run's clock, and the lead's evidence as it stood.
    private void ReportOnline(StartupCoordinator.Boundary boundary)
    {
        long at = boundary.ReleaseNanoseconds;
        OnlineEvent online = _coordinator.Online ?? throw new InvalidOperationException("The start is online with no published event.");
        string evidence = string.Join("; ", online.Steps.Zip(online.Evidence, static (step, proof) => $"{step}: {proof}"));
        long transition = ServiceLookup.Get<IRunClock>().MillisecondsAt(FrameClock.Timestamp(online.AtNanoseconds));
        Line(string.Create(CultureInfo.InvariantCulture, $"online attempt={online.Attempt} boundary-frame={MixerClock.Frame(at)} boundary-ns={at} scheduled-frame={MixerClock.Frame(boundary.AtNanoseconds)} waited-for-turn={(boundary.WaitedForTurn ? "true" : "false")} waited-through-frame={WaitedThrough(boundary)} transition-ms={transition} animation-turn-shown={(boundary.AnimationTurnShown ? "true" : "false")} animation-behind-ms={Milliseconds(boundary.AnimationBehindNanoseconds):F1} animation-allowed-ms={Milliseconds(boundary.AnimationAllowedNanoseconds):F1} animation-longest-gap-ms={Milliseconds(boundary.AnimationLongestGapNanoseconds):F1} lead-received={_leadIn?.Received} lead-status={_leadIn?.Status} run={online.Run} evidence=\"{evidence}\""));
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
    // attempt for good: its cause is named, before the cancellation marks every step lost, and the attempt is cancelled. Where
    // the registration permits the browser audio step to start degraded, a failure of the page's Web Audio alone ends nothing
    // but its own part (WebAudioFailed). Without the permission, a first attempt lost only because the mixer's cycles skipped
    // part of its lead is followed by one more (Retry).
    private bool Ended(string? waitingFor, DesktopFrames frames)
    {
        // A committed start is online whatever was lost with it (a degraded one holds its permitted step lost): nothing ends it.
        bool refused = _boundary is { IsRefused: true };
        if (_cancelled || _coordinator.IsCommitted || !(_coordinator.IsLost || refused) || (refused && !Reached(_boundary!.AtNanoseconds)))
        {
            return false;
        }

        bool animation = _boundary is { AnimationRefused: true };
        string step = EndedStep(waitingFor, refused, animation);
        if (WebAudioFailure(refused, animation, step) is { } failure)
        {
            return WebAudioFailed(refused, failure, frames);
        }

        string cause = (refused, step) switch
        {
            _ when _stalled => "output-stalled",
            (true, FinalAnimation) => string.Create(CultureInfo.InvariantCulture, $"{(_boundary!.AnimationTurnShown ? "animation-behind" : "animation-unfinished")} turn-shown={(_boundary.AnimationTurnShown ? "true" : "false")} behind-ms={Milliseconds(_boundary.AnimationBehindNanoseconds):F1} allowed-ms={Milliseconds(_boundary.AnimationAllowedNanoseconds):F1} longest-gap-ms={Milliseconds(_boundary.AnimationLongestGapNanoseconds):F1}"),
            (true, FinalBoundary) => MissedMixerCycle,
            (true, _) when _deadlinePlan && !_coordinator.MandatoryLostIn(_boundary!.DecidedState) => TimedOut,
            (true, _) => "unproven-step",
            (false, _) when _timedOut => TimedOut,
            (false, _) when _attempt.IsCancellationRequested => "cancelled",
            _ => LostStep,
        };
        Line(string.Create(CultureInfo.InvariantCulture, $"attempt={_coordinator.Attempt} state={(refused ? "refused" : "lost")} cause={cause} step=\"{step}\" lead={_leadIn?.Status.ToString() ?? Unplanned}"));

        // Without the permission, the lead's skip is this attempt's cause when the lead was lost as misaligned and the end names
        // the browser audio step or the boundary's own cycle, which a skip across the hit's cycle refuses in the same callback.
        // A timeout, a cancellation, the final animation or any other step is another cause.
        bool skipped = !_coordinator.PermitsDegraded && !_retried && !_coordinator.IsCommitted && !animation && !_stalled
            && _leadIn is { Status: BrowserLeadIn.LeadStatus.Misaligned }
            && (cause is LostStep or "unproven-step" or MissedMixerCycle)
            && (string.Equals(step, Audio()?.Name, StringComparison.Ordinal) || string.Equals(step, FinalBoundary, StringComparison.Ordinal));
        Cancel();
        if (skipped)
        {
            Retry(frames);
        }
        else if (FailureShown(cause, step) is { } shown)
        {
            // The start stays offline with the window open: its heading and specific cause in the lower left, and the title.
            frames.ShowStartupFailure(shown.Cause, shown.Title);
        }

        return true;
    }

    // The step an end names. Only the step's name and the kind of end are written: a step's reason may carry an error's own
    // text. The named stall of the output comes first; then an output that skipped the scheduled sample, which refused the
    // boundary whatever its steps held, so the cycle is what was missed, not a step a degraded boundary permits to be
    // unproven; then the final animation that refused it; else what the decision lacked for a refusal, whatever was reported
    // between the decision and its handoff, or what the attempt waits for.
    private string EndedStep(string? waitingFor, bool refused, bool animation)
    {
        if (_stalled)
        {
            return MixerOutputStep.StepName;
        }

        if (_boundary is { Missed: true })
        {
            return FinalBoundary;
        }

        if (animation)
        {
            return FinalAnimation;
        }

        return Named(refused ? _coordinator.WaitingIn(_boundary!.DecidedState) : waitingFor);
    }

    // The cause, when this end is a failure of the page's Web Audio alone and the registration permits the browser audio step
    // to start degraded: its step lost with every mandatory step unlost, or an ordinary boundary refused only for its lead (the
    // step unproven at the hit's cycle, or a skip across that cycle that also misaligned the lead). A stall, the deadline, a
    // cancellation, the final animation, a degraded boundary's refusal or any mandatory step is another end. The browser audio
    // step's loss is read from the coordinator, not from its waiting text, which names a mandatory step still unproven first.
    private string? WebAudioFailure(bool refused, bool animation, string step)
    {
        long state = refused ? _boundary!.DecidedState : 0;
        bool mandatoryLost = refused ? _coordinator.MandatoryLostIn(state) : _coordinator.IsMandatoryLost;
        if (!_coordinator.PermitsDegraded || mandatoryLost || _stalled || _timedOut || _attempt.IsCancellationRequested || animation)
        {
            return null;
        }

        if (!refused)
        {
            return LostStep;
        }

        if (_boundary is not { Degraded: false })
        {
            return null;
        }

        if (string.Equals(step, Audio()?.Name, StringComparison.Ordinal))
        {
            return StartupCoordinator.LostIn(state) ? LostStep : "unproven-step";
        }

        return string.Equals(step, FinalBoundary, StringComparison.Ordinal) && _leadIn is { Status: BrowserLeadIn.LeadStatus.Misaligned } ? MissedMixerCycle : null;
    }

    // A failure of the page's Web Audio alone. Under the deadline's degraded boundary it is noted once and changes nothing.
    // Otherwise the first attempt that can still plan its own lead before the deadline's finish ends and one fresh attempt
    // follows, and any other attempt goes on without Web Audio to the deadline.
    private bool WebAudioFailed(bool refused, string failure, DesktopFrames frames)
    {
        // Once the attempt went on without Web Audio, its loss changes nothing more: the deadline's finish decides the start.
        if (_audioGivenUp && !refused)
        {
            return false;
        }

        string lead = _leadIn?.Status.ToString() ?? Unplanned;
        if (_boundary is { Degraded: true } && !refused)
        {
            if (!_audioLossNoted)
            {
                _audioLossNoted = true;
                Line(string.Create(CultureInfo.InvariantCulture, $"web-audio attempt={_coordinator.Attempt} state=lost reason={failure} lead={lead} then=deadline"));
            }

            return false;
        }

        if (!_retried && !_coordinator.IsCommitted && frames.Seconds < DeadlinePlanFrom(frames))
        {
            string step = string.Equals(failure, MissedMixerCycle, StringComparison.Ordinal) ? FinalBoundary : Audio()!.Name;
            Line(string.Create(CultureInfo.InvariantCulture, $"attempt={_coordinator.Attempt} state={(refused ? "refused" : "lost")} cause={failure} step=\"{step}\" lead={lead}"));
            Cancel();
            Retry(frames);
            return true;
        }

        Line(string.Create(CultureInfo.InvariantCulture, $"web-audio attempt={_coordinator.Attempt} state={(refused ? "refused" : "lost")} reason={failure} lead={lead} then=deadline"));
        GiveUpAudio(frames);
        return true;
    }

    // The attempt goes on without the page's Web Audio: its finish is withdrawn, its lead kept out of the mix and the page's
    // play released, and no lead is asked of it again. The deadline's finish (PlanDeadline) then decides the start, online
    // degraded only with every mandatory step proven at its hit's cycle.
    private void GiveUpAudio(DesktopFrames frames)
    {
        if (_plan is not null && !frames.WithdrawFinish())
        {
            Cancel();
            return;
        }

        _audioGivenUp = true;
        _leadIn?.Cancel();
        ReleasePage();
        _plan = null;
        _boundary = null;
        _deadlinePlan = false;
        Line(string.Create(CultureInfo.InvariantCulture, $"finish state=withdrawn attempt={_coordinator.Attempt} without=\"{Audio()?.Name}\" deadline-ms={_deadlineMilliseconds}"));
    }

    // The one more attempt: the first's finish withdrawn, so its release is never asked again and its visual proof starts
    // again; a new cancellation, a new page execution (the page refuses a released one for good) and no plan, lead or
    // boundary of the first; the coordinator hands every step fresh evidence. The first attempt's late page answers reach only
    // its own state, and its lead's stream stays out of the mix.
    private void Retry(DesktopFrames frames)
    {
        if (!frames.WithdrawFinish())
        {
            return;
        }

        string lead = _leadIn?.Status.ToString() ?? Unplanned;
        _retried = true;
        _endedAttempts.Add(_attempt);
        _attempt = new CancellationTokenSource();
        _pageExecution = ServiceLookup.Get<IRandomGenerator>().NewGuid();
        _pageReleased = false;
        _plan = null;
        _leadIn = null;
        _boundary = null;
        _deadlinePlan = false;
        _audioGivenUp = false;
        _audioLossNoted = false;
        _commanded = false;
        _preparing = false;
        _prepared = new StrongBox<int>();
        _eligibleFrom = 0;
        _leadStatus = null;
        _leadStream = -1;
        _leadSound = -1;
        _leadLate = -1;
        _cancelled = false;
        int attempt = _coordinator.BeginAttempt(_attempt.Token);
        Line(string.Create(CultureInfo.InvariantCulture, $"retry attempt={attempt} after=\"{Audio()?.Name}\" lead={lead}"));
    }

    // Once the deadline has passed with the start not committed, cancels the attempt: the coordinator then marks every step
    // lost, unless a commit won first, and the end (Ended) names the check the start was waiting for when it passed. The
    // deadline's own boundary, until it is refused, decides the start instead, or its stall (Watch) ends it: a cycle that is
    // deciding it now, its checks still running, is never cut short here.
    private void TimeOut()
    {
        // A loss or a decided boundary already ends the attempt with its own cause.
        if (_timedOut || _coordinator.IsCommitted || (_coordinator.IsLost && !_audioGivenUp) || _boundary is { IsRefused: true }
            || (_deadlinePlan && _boundary is { IsRefused: false }) || _boundary is { WaitingForTurn: true }
            || ServiceLookup.Get<TimeProvider>().GetTimestamp() < _deadlineAt)
        {
            return;
        }

        _timedOut = true;
        _attempt.Cancel();
    }

    // A final boundary not committed StallAllowance after its scheduled handoff, read on the lookup's clock and so independent
    // of the callback that may never come: the boundary itself refuses any later cycle (CommitBefore), and here the mixer
    // output step is lost naming the stall and the attempt is cancelled, so the boundary can never commit and its hit never
    // plays. A callback that is deciding the boundary now, stalled or not, commits only if its compare-exchange comes before
    // the loss's; a commit that won first keeps the start online.
    private void Watch()
    {
        // A boundary waiting for its late turn is decided by the cycles that keep coming, at the latest at its turn limit; the
        // same cutoff after that limit names an output that stopped supplying them, so the wait never outlasts it.
        bool waiting = _boundary is { WaitingForTurn: true };
        if (_stalled || _cancelled || _boundary is not { IsCommitted: false } boundary || _coordinator.IsCommitted
            || (boundary.IsRefused && !boundary.Expired)
            || ServiceLookup.Get<TimeProvider>().GetTimestamp() < (waiting ? CommitBefore(boundary.TurnBefore) : boundary.CommitBefore))
        {
            return;
        }

        // A callback whose compare-exchange came first committed the start: it is online, nothing is cancelled and no stall
        // is named. Once the loss is in the state word, no commit can follow it.
        _coordinator.EvidenceOf(MixerOutputStep.StepName)?.ReportLost(waiting
            ? "Denice Audio did not supply an output cycle within 200 ms of the late turn's limit"
            : "Denice Audio did not supply the final output cycle within 200 ms of its scheduled handoff");
        if (!_coordinator.IsCommitted)
        {
            _attempt.Cancel();
        }

        _stalled = !_coordinator.IsCommitted;
    }

    // The earliest timestamp of the lookup's clock at which the run's clock reads the deadline: found on the run's clock itself,
    // which counts whole milliseconds from the run's zero, so the deadline is taken neither a fraction of a millisecond early
    // nor late, wherever the frame clock's origin lies.
    private long DeadlineTimestamp()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        IRunClock run = ServiceLookup.Get<IRunClock>();
        long target = _deadlineMilliseconds;
        long low = clock.GetTimestamp();
        if (run.MillisecondsAt(low) >= target)
        {
            return low;
        }

        long high = low + clock.TimestampFrequency;
        while (run.MillisecondsAt(high) < target)
        {
            high += checked(clock.TimestampFrequency * Math.Max(1, (target - run.MillisecondsAt(high)) / 1_000));
        }

        // The run's clock never reads less at a later timestamp: the first timestamp reading the deadline lies in (low, high].
        while (high - low > 1)
        {
            long middle = low + ((high - low) / 2);
            if (run.MillisecondsAt(middle) >= target)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;
    }

    // The frame-clock time from which the deadline's finish is planned: the lead and its arrival bound before the deadline,
    // and one spacing of the boot show's shared keyframes more, so a pass of the main loop that comes late by less than that
    // still plans the finish at the first shared keyframe at or after the deadline.
    // The deadline's finish is planned as soon as a finish of the start's own, planned from then on, could no longer land
    // before the first shared keyframe at or after the deadline: it blocks no earlier healthy finish, and a pass of the main
    // loop up to the lead's arrival bound and one shared keyframe spacing late still plans that keyframe.
    private double DeadlinePlanFrom(DesktopFrames frames) =>
        FirstJitterAt(frames) - SharedSpacing - HostSound.Inviting.LeadSeconds - ((double)LeadArrivalBoundFrames / MixerCore.SampleRate);

    private bool DeadlineDue(DesktopFrames frames) => _coordinator.PermitsDegraded && frames.Seconds > DeadlinePlanFrom(frames);

    // The first shared keyframe of the frame clock at or after the deadline: the deadline's finish lands on it, or not at all.
    private double FirstJitterAt(DesktopFrames frames) => Math.Ceiling((frames.SecondsAt(_deadlineAt) - 1e-9) / SharedSpacing) * SharedSpacing;

    // The finish at the deadline, planned in advance whatever is proven by then: the jitter at the first shared keyframe at or
    // after the deadline, and the hit, which the boundary is, at the first frame of the mixer's sequence at or after both. A
    // pass of the main loop so late that the lead's time and the complete turn no longer fit before that keyframe ends the
    // attempt at the deadline naming the final animation, with no THUMP: the deadline's finish is never later, and no turn is
    // cut short. Its
    // boundary is the degraded one: a complete, correctly played lead still counts, so the start goes online whole; without
    // it, every mandatory step proven at the hit's cycle takes the start online degraded; any mandatory step unproven ends it
    // naming that step. An attempt still able to play the lead gets one, commanded only if the page is prepared in time; an
    // attempt that went on without Web Audio plays the hit alone.
    private void PlanDeadline(DesktopFrames frames)
    {
        HostSound sound = HostSound.Inviting;
        bool withLead = !_audioGivenUp && !_coordinator.IsLost;
        double deadline = frames.SecondsAt(_deadlineAt);
        double from = Math.Max(frames.Seconds, deadline - sound.LeadSeconds);
        double first = FirstJitterAt(frames);
        StartupCoordinator.Boundary? boundary = null;
        FinishPlan? plan = frames.PlanFinish(from, () => Release(boundary));
        if (plan is not { } planned)
        {
            return;
        }

        if (planned.JitterAt > first + 1e-6)
        {
            _ = frames.WithdrawFinish();
            _impossible =
            [
                string.Create(CultureInfo.InvariantCulture, $"finish state=impossible kind=deadline planned-from={from:F3} first-jitter-at={first:F3} jitter-at={planned.JitterAt:F3} deadline-ms={_deadlineMilliseconds} needs-ms={Math.Max(sound.LeadSeconds, BootShow.CoinTurnSeconds + BootShow.CoinStillSeconds) * 1_000:F0}"),
                string.Create(CultureInfo.InvariantCulture, $"attempt={_coordinator.Attempt} state=lost cause=timeout step=\"{FinalAnimation}\" lead={_leadIn?.Status.ToString() ?? Unplanned}"),
            ];
            return;
        }

        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        long hit = Math.Max(mixer.FrameAt(planned.LeadAtNanoseconds) + sound.CueFrame, DeadlineFrame());
        long heardFrom = hit - sound.CueFrame;
        long at = MixerClock.Nanoseconds(hit);
        boundary = _coordinator.ArmDegradedBoundary(at, frames.FinalAnimation(planned), CommitBefore(FrameClock.Timestamp(at)));
        BrowserLeadIn? leadIn = null;
        if (withLead)
        {
            // Streams the page opens from here on may carry the lead, should the page be prepared only now.
            if (!_preparing)
            {
                _eligibleFrom = mixer.NextRegistration();
            }

            IStartupEvidence evidence = AudioEvidence() ?? throw new InvalidOperationException("The browser audio step was not started.");
            leadIn = new BrowserLeadIn(sound.LeadLeft, sound.LeadRight, heardFrom, LeadArrivalBoundFrames, _eligibleFrom, evidence);
            Audio()!.Planned(leadIn);
            _leadIn = leadIn;
        }

        mixer.BeginWarmUp(leadIn, new CueHit(sound.FromCue(), hit, boundary));
        _boundary = boundary;
        _plan = planned;
        _deadlinePlan = true;
        long handoff = ServiceLookup.Get<IRunClock>().MillisecondsAt(FrameClock.Timestamp(boundary.AtNanoseconds));
        Line(string.Create(CultureInfo.InvariantCulture, $"finish state=planned kind=deadline lead-at={planned.LeadAt:F3} jitter-at={planned.JitterAt:F3} deadline-at={deadline:F6} deadline-ms={_deadlineMilliseconds} first-jitter-at={first:F3} handoff-frame={hit} handoff-ms={handoff} lead={(withLead ? "planned" : "none")}"));
    }

    // The first frame of the mixer's sequence whose moment the run's clock reads at or after the deadline, read as the online
    // line reads a boundary's moment, so no handoff is reported before the deadline.
    private long DeadlineFrame()
    {
        IRunClock run = ServiceLookup.Get<IRunClock>();
        long target = _deadlineMilliseconds;
        long frame = MixerClock.Frame(FrameClock.Nanoseconds(_deadlineAt));
        while (run.MillisecondsAt(FrameClock.Timestamp(MixerClock.Nanoseconds(frame - 1))) >= target)
        {
            frame--;
        }

        while (run.MillisecondsAt(FrameClock.Timestamp(MixerClock.Nanoseconds(frame))) < target)
        {
            frame++;
        }

        return frame;
    }

    private void Plan(DesktopFrames frames)
    {
        // The plan leaves the page the arrival bound to start its lead: the earliest the lead may be due is that long from now.
        double from = frames.Seconds + ((double)LeadArrivalBoundFrames / MixerCore.SampleRate);
        StartupCoordinator.Boundary? boundary = null;

        // Only the mixer cycle that holds the hit decides the boundary; the jitter only reads what it decided.
        FinishPlan? plan = frames.PlanFinish(from, () => Release(boundary));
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
        long at = MixerClock.Nanoseconds(heardFrom + sound.CueFrame);
        boundary = _coordinator.ArmBoundary(at, frames.FinalAnimation(planned), CommitBefore(FrameClock.Timestamp(at)), _deadlineAt);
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
        StrongBox<int> prepared = _prepared;
        ServiceLookup.Get<ILeadInPage>().Prepare(_pageExecution, () => Volatile.Write(ref prepared.Value, 1), reason => evidence?.ReportLost(reason), _attempt.Token);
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
        ReleasePage();
    }

    // Releases the page's play of the attempt's execution, once.
    private void ReleasePage()
    {
        if (!_pageReleased)
        {
            _pageReleased = true;
            ServiceLookup.Get<ILeadInPage>().Release(_pageExecution);
        }
    }

    /// <summary>What a mandatory startup failure shows while the window is open: its specific cause and the window title.</summary>
    /// <param name="Cause">The specific cause, shown in the lower left under the heading.</param>
    /// <param name="Title">The window title.</param>
    private sealed record FailureMessage(string Cause, string Title);
}
