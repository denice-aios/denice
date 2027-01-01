// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Recording;

namespace Denice.Desktop.Startup;

/// <summary>
/// The one owner of the start's transition to online, the THUMP. Its plan is the steps registered with it, frozen when it is made: each registered step is a required
/// result with no default success, and an empty plan or a step named twice is refused. Each attempt starts every result
/// unproven and hands each step its own evidence handle; a report from an earlier attempt, or from a handle that has
/// reported a loss, never counts, and a step that throws keeps the start closed and is named. The owner arms the final
/// boundary for the current attempt at the moment it planned for the cue's hit, and only that boundary can commit, only at
/// or after its moment, only while every result of its attempt is proven, and only once: the commit is one atomic change
/// of a single state word that holds every result, the attempt and the armed boundary, so a loss, a new attempt or a
/// re-armed boundary and the commit can never both win, and the one call that wins is the only one told so. After the
/// commit a loss changes live health only. The event is published to observers by <see cref="Publish"/>, off the audio
/// thread, with the boundary's own moment; every later observer receives the same event. Thread-safe; the boundary's
/// commit neither locks nor allocates.
/// </summary>
internal sealed class StartupCoordinator : IStartupState
{
    /// <summary>The most required steps one plan can hold: two bits each in the state word, proven and lost.</summary>
    internal const int MaximumSteps = 15;

    /// <summary>The loss of every step a cancelled attempt had not already lost: a fixed description.</summary>
    internal const string AttemptCancelled = "the attempt was cancelled";

    // The evidence of a step permitted to start degraded that went online unproven, and the losses the coordinator reports
    // itself for a step's start: fixed descriptions, which that evidence may name. An error's own text never follows them.
    private const string UnprovenProof = "unproven";
    private const string StartCancelled = "its start was cancelled";
    private const string StartFailed = "its start failed";

    private const int LostShift = 15;
    private const int AttemptShift = 30;
    private const int BoundaryShift = 45;
    private const long FieldMask = (1L << 15) - 1;
    private const long CommittedBit = 1L << 62;

    private readonly string[] _names;
    private readonly Type[] _types;
    private readonly Type?[] _sources;
    private readonly string?[] _lost;
    private readonly string?[] _described;
    private readonly IReadOnlyList<string>[] _declared;
    private readonly long _all;
    private readonly long _degradable;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource<OnlineEvent> _online = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Action<long>> _followers = [];
    private readonly object _key = new();
    private readonly Guid _run;
    private readonly Action<OnlineEvent>? _announce;
    private OnlineEvent? _published;

    private Evidence[] _handles = [];
    private long _state;
    private Boundary? _armed;
    private Boundary? _previous;
    private long _onlineAt;

    private StartupCoordinator(IStartupStep[] steps, long degradable, Guid run, Action<OnlineEvent>? announce)
    {
        _run = run;
        _announce = announce;
        _degradable = degradable;
        _names = Array.ConvertAll(steps, step => step.Name);
        _types = Array.ConvertAll(steps, step => step.GetType());
        _sources = Array.ConvertAll(steps, step => step.Source);
        _lost = new string?[steps.Length];
        _described = new string?[steps.Length];
        _declared = Array.ConvertAll(_types, Declared);
        _all = (1L << steps.Length) - 1;
    }

    /// <inheritdoc />
    public Task<OnlineEvent> WhenOnline => _online.Task;

    /// <inheritdoc />
    public string? WaitingFor => WaitingIn(Volatile.Read(ref _state));

    /// <summary>
    /// Gets a value indicating whether a step of the current attempt has lost its result: no ordinary boundary of the attempt
    /// can commit.
    /// </summary>
    internal bool IsLost => LostIn(Volatile.Read(ref _state));

    /// <summary>Gets a value indicating whether the registration permits a step of the plan to start degraded.</summary>
    internal bool PermitsDegraded => _degradable != 0;

    /// <summary>
    /// Gets a value indicating whether a step the plan requires of every start, one its registration did not permit to start
    /// degraded, has lost its result in the current attempt: then no boundary of the attempt can commit, degraded or not.
    /// </summary>
    internal bool IsMandatoryLost => MandatoryLostIn(Volatile.Read(ref _state));

    /// <summary>
    /// Gets a value indicating whether every step the plan requires of every start is proven in the current attempt and none
    /// of them is lost: what a degraded boundary needs, whatever a step permitted to start degraded holds.
    /// </summary>
    internal bool MandatoryProven
    {
        get
        {
            long state = Volatile.Read(ref _state);
            long mandatory = _all & ~_degradable;
            return AttemptOf(state) != 0 && (state & mandatory) == mandatory && ((state >> LostShift) & mandatory) == 0;
        }
    }

    /// <summary>Gets the published online event; null until <see cref="Publish"/> has published it.</summary>
    internal OnlineEvent? Online
    {
        get
        {
            lock (_gate)
            {
                return _published;
            }
        }
    }

    /// <summary>Gets a value indicating whether the transition has been committed.</summary>
    internal bool IsCommitted => (Volatile.Read(ref _state) & CommittedBit) != 0;

    /// <summary>Gets the boundary the start committed with, the winning one, or <see langword="null"/> before the commit.</summary>
    internal Boundary? CommittedBoundary
    {
        get
        {
            long state = Volatile.Read(ref _state);
            if ((state & CommittedBit) == 0)
            {
                return null;
            }

            lock (_gate)
            {
                return Winner(state);
            }
        }
    }

    /// <summary>Gets the current attempt; 0 before the first.</summary>
    internal int Attempt => AttemptOf(Volatile.Read(ref _state));

    /// <summary>
    /// Makes the coordinator over the steps registered now, read from the lookup itself: their names, in order, are its
    /// whole plan, frozen from here on. No caller supplies them.
    /// </summary>
    /// <param name="run">The run whose start it coordinates: its online event names it.</param>
    /// <param name="missing">
    /// Gives the name of a step its maker needs that the steps lack, or <see langword="null"/>: checked once, on the plan as
    /// it is made; every attempt then starts exactly the plan's steps, by name and by type.
    /// </param>
    /// <param name="announce">
    /// Told the event once, as <see cref="Publish"/> makes it and before any observer: the event's task and the followers are
    /// told after it. Bound here, once, and held by the coordinator alone.
    /// </param>
    /// <returns>The coordinator, before its first attempt.</returns>
    /// <exception cref="InvalidOperationException">The registered steps are none, too many, register a step twice or under an empty name, or lack one its maker needs.</exception>
    internal static StartupCoordinator Create(Guid run, Func<IReadOnlyList<IStartupStep>, string?> missing, Action<OnlineEvent>? announce = null)
    {
        ArgumentNullException.ThrowIfNull(missing);
        IStartupStep[] steps = Validated(ServiceLookup.All<IStartupStep>());
        if (missing(steps) is { } lacking)
        {
            throw new InvalidOperationException($"The start's plan lacks {lacking}: the start could never prove it, so it stays closed.");
        }

        return new(steps, Degradable(steps), run, announce);
    }

    /// <summary>Whether a step has lost its result in a word of the coordinator's state.</summary>
    /// <param name="state">The state word.</param>
    /// <returns><see langword="true"/> when any step's lost bit is set.</returns>
    internal static bool LostIn(long state) => ((state >> LostShift) & FieldMask) != 0;

    /// <summary>
    /// Tells <paramref name="online"/> the committed boundary's moment once this coordinator publishes its one transition
    /// (<see cref="Publish"/>), on the publishing thread; at once when it already has. The moment is only ever the winning
    /// boundary's: nothing accepts a success time from outside.
    /// </summary>
    /// <param name="online">Told the moment the start went Online.</param>
    internal void Follow(Action<long> online)
    {
        ArgumentNullException.ThrowIfNull(online);
        lock (_gate)
        {
            if (!_online.Task.IsCompleted)
            {
                _followers.Add(online);
                return;
            }
        }

        online(Volatile.Read(ref _onlineAt));
    }

    /// <summary>
    /// Says whether every step of the current attempt but the one named has proven its result and none has lost it: what the
    /// owner waits for before it spends the step that is proven last.
    /// </summary>
    /// <param name="name">The step left out.</param>
    /// <returns>Whether the other steps are all proven.</returns>
    internal bool AllProvenExcept(string name)
    {
        long state = Volatile.Read(ref _state);
        if (AttemptOf(state) == 0 || ((state >> LostShift) & FieldMask) != 0)
        {
            return false;
        }

        for (int index = 0; index < _names.Length; index++)
        {
            if ((state & (1L << index)) == 0 && !string.Equals(_names[index], name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Begins a new attempt: every result is unproven again, every handle and boundary of an earlier attempt stops
    /// counting, and every step of the plan is started with its own handle for this one: the coordinator reads them from the lookup itself, in
    /// one read, and starts exactly what it read, after checking it is the plan; no caller supplies them. A step that throws, at once or
    /// later, is lost for this attempt, with its error as the reason. Refused once the transition has been committed.
    /// </summary>
    /// <param name="stop">Ends the steps' work for this attempt.</param>
    /// <returns>The attempt.</returns>
    /// <exception cref="InvalidOperationException">
    /// The registered steps are not exactly the plan's (one was added, removed, or registered twice), or lack one its maker needs.
    /// </exception>
    /// <exception cref="InvalidOperationException">The transition has been committed, or attempts have run out.</exception>
    internal int BeginAttempt(CancellationToken stop)
    {
        int attempt;
        IStartupStep[] steps = Registered();

        Evidence[] handles = new Evidence[_names.Length];
        lock (_gate)
        {
            long state = Volatile.Read(ref _state);
            if ((state & CommittedBit) != 0)
            {
                throw new InvalidOperationException("The start is already online; its transition is never repeated.");
            }

            attempt = AttemptOf(state) + 1;
            if (attempt > FieldMask)
            {
                throw new InvalidOperationException("The start has run out of attempts.");
            }

            Change(attempt, static (attempt, _) => (long)attempt << AttemptShift);
            Array.Clear(_lost);
            Array.Clear(_described);
            _armed = null;
            _previous = null;
            for (int index = 0; index < handles.Length; index++)
            {
                handles[index] = new Evidence(this, index, attempt);
            }

            _handles = handles;
        }

        // A cancelled attempt is rejected: every result it proved is lost, and none of its handles counts again.
        _ = stop.UnsafeRegister(static (held, _) => ((Evidence[])held!)[0].Owner.Cancel((Evidence[])held!), handles);

        for (int index = 0; index < handles.Length; index++)
        {
            Evidence handle = handles[index];
            Task started;
            try
            {
                started = steps[index].StartAsync(handle, stop) ?? Task.CompletedTask;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                started = Task.FromException(error);
            }

            _ = started.ContinueWith(
                static (task, held) => ((Evidence)held!).Failed(task.IsCanceled ? StartCancelled : $"failed: {task.Exception!.GetBaseException().Message}", task.IsCanceled ? null : StartFailed),
                handle,
                CancellationToken.None,
                TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return attempt;
    }

    /// <summary>
    /// Arms the final boundary for the current attempt at the moment the owner planned for the cue's hit; any boundary armed
    /// before it stops counting. Refused before the first attempt and once committed.
    /// </summary>
    /// <param name="atNanoseconds">The boundary's moment, in host nanoseconds of the mixer's cycles.</param>
    /// <param name="animation">The final animation the decision requires on screen.</param>
    /// <param name="commitBefore">
    /// The lookup's clock's timestamp from which the boundary can no longer commit, read in the cycle that decides it:
    /// Denice Audio's cycle that came too late; <see cref="long.MaxValue"/> for none.
    /// </param>
    /// <param name="turnBefore">
    /// The lookup's clock's timestamp until which a decision that lacks only the final animation's turn on screen waits for
    /// it, the hit held, instead of refusing; <see cref="long.MaxValue"/> for no wait.
    /// </param>
    /// <returns>The boundary, the one thing that can commit the transition.</returns>
    /// <exception cref="InvalidOperationException">No attempt has begun, the transition is committed, or boundaries have run out.</exception>
    internal Boundary ArmBoundary(long atNanoseconds, IFinalAnimation animation, long commitBefore = long.MaxValue, long turnBefore = long.MaxValue) => Arm(atNanoseconds, animation, degraded: false, commitBefore, turnBefore);

    /// <summary>
    /// Arms the final boundary for the current attempt as <see cref="ArmBoundary"/> does, but one that commits with every
    /// mandatory result proven while a step its registration permits to start degraded (<see cref="DegradedPermission"/>) is
    /// unproven or lost; a mandatory step unproven or lost still refuses it. The owner arms it only once the start's deadline
    /// allows a degraded start.
    /// </summary>
    /// <param name="atNanoseconds">The boundary's moment, in host nanoseconds of the mixer's cycles.</param>
    /// <param name="animation">The final animation the decision requires on screen.</param>
    /// <param name="commitBefore">
    /// The lookup's clock's timestamp from which the boundary can no longer commit, read in the cycle that decides it:
    /// Denice Audio's cycle that came too late; <see cref="long.MaxValue"/> for none.
    /// </param>
    /// <returns>The boundary, the one thing that can commit the transition.</returns>
    /// <exception cref="InvalidOperationException">
    /// No step may start degraded, no attempt has begun, the transition is committed, or boundaries have run out.
    /// </exception>
    internal Boundary ArmDegradedBoundary(long atNanoseconds, IFinalAnimation animation, long commitBefore = long.MaxValue)
    {
        if (_degradable == 0)
        {
            throw new InvalidOperationException("No step of the start's plan is permitted to start degraded, so no boundary may commit without one.");
        }

        return Arm(atNanoseconds, animation, degraded: true, commitBefore, long.MaxValue);
    }

    /// <summary>
    /// Gets the current attempt's evidence of the step registered under <paramref name="name"/>: only the coordinator's holder,
    /// the start's owner, can report for a step its proof comes in outside a callback of the step itself.
    /// </summary>
    /// <param name="name">The step's name.</param>
    /// <returns>The evidence; null before the first attempt.</returns>
    /// <exception cref="ArgumentException">No step is registered under that name.</exception>
    internal IStartupEvidence? EvidenceOf(string name)
    {
        int index = Array.IndexOf(_names, name);
        if (index < 0)
        {
            throw new ArgumentException($"No start step is registered as {name}.", nameof(name));
        }

        lock (_gate)
        {
            return index < _handles.Length ? _handles[index] : null;
        }
    }

    /// <summary>
    /// What the start waits for in a word of the coordinator's state: <see cref="WaitingFor"/> of the current word, or of the word
    /// a boundary was decided with (<see cref="Boundary.DecidedState"/>), so a refusal names what it lacked at its decision.
    /// </summary>
    /// <param name="state">The state word.</param>
    /// <returns>The waiting text, or <see langword="null"/> once committed.</returns>
    internal string? WaitingIn(long state)
    {
        lock (_gate)
        {
            if ((state & CommittedBit) != 0)
            {
                return null;
            }

            if (AttemptOf(state) == 0)
            {
                return "the start has not begun";
            }

            // Every mandatory step before any the registration permits to start degraded, whose own result never blocks a
            // degraded start: with no permission, the plan's steps in order, as one group.
            return Lacking(state, _all & ~_degradable) ?? Lacking(state, _degradable)
                ?? (BoundaryOf(state) == 0 ? "the final boundary to be planned" : "the final boundary");
        }
    }

    /// <summary>Whether a step the plan requires of every start has lost its result in a word of the coordinator's state.</summary>
    /// <param name="state">The state word.</param>
    /// <returns><see langword="true"/> when a mandatory step's lost bit is set.</returns>
    internal bool MandatoryLostIn(long state) => ((state >> LostShift) & FieldMask & ~_degradable) != 0;

    /// <summary>
    /// Publishes the committed transition to its observers, off the audio thread; nothing before the commit, and the same
    /// event every time after it. Its one time is the committed winner's; the announcement bound at construction is told the
    /// event first, as it is made.
    /// </summary>
    /// <returns><see langword="true"/> when the transition has been committed and its event is published.</returns>
    internal bool Publish()
    {
        long state = Volatile.Read(ref _state);
        if ((state & CommittedBit) == 0)
        {
            return false;
        }

        Action<long>[] told = [];
        long at = 0;
        lock (_gate)
        {
            if (!_online.Task.IsCompleted)
            {
                Boundary winner = Winner(state);
                at = _onlineAt = winner.TransitionNanoseconds;
                told = [.. _followers];
                _followers.Clear();

                // The committed word no longer changes: the steps permitted to start degraded that it holds unproven are the
                // ones the start went online without. Each has the committed state's word as its evidence, whatever its own
                // proof says later: a report that came after the commit never changes what went online.
                long without = _degradable & ~state & _all;
                IStartupStep[] registered = Registered();
                string[] evidence = [.. Enumerable.Range(0, registered.Length).Select(index => (without & (1L << index)) != 0 ? Unproven(state, index) : registered[index].Proof)];
                int[] places = [.. Enumerable.Range(0, _names.Length).Where(index => (without & (1L << index)) != 0)];
                string[] degraded = [.. places.Select(index => _names[index])];
                string?[] causes = [.. places.Select(index => Lost(state, index))];
                _published = new OnlineEvent(_run, winner.Attempt, at, Array.AsReadOnly(_names), Array.AsReadOnly(evidence), Array.AsReadOnly(degraded), Array.AsReadOnly(causes));
                _announce?.Invoke(_published.Value);
                _ = _online.TrySetResult(_published.Value);
            }
        }

        foreach (Action<long> online in told)
        {
            online(at);
        }

        return true;
    }

    // The registered steps as a plan: at least one, at most MaximumSteps, each present, named, and named once. The locator
    // hands each registered instance out once (Layer.All), so a step registered twice can only show as its name twice.
    private static IStartupStep[] Validated(IReadOnlyList<IStartupStep> steps)
    {
        if (steps.Count == 0)
        {
            throw new InvalidOperationException("The start's plan registers no step, so nothing could prove it online.");
        }

        if (steps.Count > MaximumSteps)
        {
            throw new InvalidOperationException($"The start's plan registers {steps.Count} steps; at most {MaximumSteps} are held.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (IStartupStep step in steps)
        {
            if (step is null)
            {
                throw new InvalidOperationException("The start's plan registers a missing step.");
            }

            if (string.IsNullOrWhiteSpace(step.Name))
            {
                throw new InvalidOperationException("The start's plan registers a step with no name.");
            }

            if (!names.Add(step.Name))
            {
                throw new InvalidOperationException($"The start's plan registers the step '{step.Name}' twice.");
            }
        }

        return [.. steps];
    }

    // The plan's steps the registration permits to start degraded, as a mask of their places: each permission names the type
    // of exactly one registered step, so only a registration grants one, never a step itself; one naming a type that no step,
    // or more than one step, of the plan is, or naming a step twice, is refused.
    private static long Degradable(IStartupStep[] steps)
    {
        long mask = 0;
        foreach (DegradedPermission permission in ServiceLookup.All<DegradedPermission>())
        {
            Type? type = permission?.Step;
            int[] places = type is null ? [] : [.. Enumerable.Range(0, steps.Length).Where(index => steps[index].GetType() == type)];
            if (places.Length != 1)
            {
                throw new InvalidOperationException(type is null
                    ? "A permission to start degraded is registered for no step type."
                    : $"A permission to start degraded is registered for {type.Name}, which {places.Length} steps of the plan are: it must name exactly one.");
            }

            int index = places[0];

            long place = 1L << index;
            if ((mask & place) != 0)
            {
                throw new InvalidOperationException($"The permission for the step '{steps[index].Name}' to start degraded is registered twice.");
            }

            mask |= place;
        }

        return mask;
    }

    // The fixed descriptions of a loss the registration's permission declares for a step of this type: none without one.
    private static IReadOnlyList<string> Declared(Type type) =>
        ServiceLookup.All<DegradedPermission>().FirstOrDefault(permission => permission?.Step == type)?.Descriptions ?? [];

    private static int AttemptOf(long state) => (int)((state >> AttemptShift) & FieldMask);

    private static long BoundaryOf(long state) => (state >> BoundaryShift) & FieldMask;

    private static string Named(Type? source) => source is null ? "no source" : source.Name;

    // The boundary a committed word won with, under the gate: the boundary armed last, or the one before it when that one won
    // just before the word took the new sequence (then the re-arm failed and the new one was never assigned).
    private Boundary Winner(long state)
    {
        long sequence = BoundaryOf(state);
        return _armed?.Sequence == sequence ? _armed : _previous!;
    }

    // The first step of a group of the plan's steps that the state lacks: a lost step, with why, before any step still
    // unproven, since the loss ended the attempt for that step.
    private string? Lacking(long state, long group)
    {
        for (int index = 0; index < _names.Length; index++)
        {
            if ((group & (1L << index)) != 0 && (state & (1L << index)) == 0 && (state & (1L << (LostShift + index))) != 0 && Volatile.Read(ref _lost[index]) is { } reason)
            {
                return $"{_names[index]} ({reason})";
            }
        }

        for (int index = 0; index < _names.Length; index++)
        {
            if ((group & (1L << index)) != 0 && (state & (1L << index)) == 0)
            {
                return _names[index];
            }
        }

        return null;
    }

    // The evidence of a step permitted to start degraded that the committed state holds unproven: "unproven", followed by its
    // loss's fixed description only, the coordinator's own (a failed start's, in place of the error's text it was reported
    // with) or one the step's permission declares. Any other reason, which may carry an error's own words, stays in the online
    // event's causes alone.
    private string Unproven(long state, int index) =>
        Lost(state, index) is { } reason && (Volatile.Read(ref _described[index]) ?? reason) is var description
            && (description is AttemptCancelled or StartCancelled or StartFailed || _declared[index].Contains(description, StringComparer.Ordinal))
            ? $"{UnprovenProof}: {description}"
            : UnprovenProof;

    // The reason of a step's loss as it was reported, when the state holds it lost.
    private string? Lost(long state, int index) => (state & (1L << (LostShift + index))) != 0 ? Volatile.Read(ref _lost[index]) : null;

    private Boundary Arm(long atNanoseconds, IFinalAnimation animation, bool degraded, long commitBefore, long turnBefore)
    {
        ArgumentNullException.ThrowIfNull(animation);
        lock (_gate)
        {
            long state = Volatile.Read(ref _state);
            if ((state & CommittedBit) != 0 || AttemptOf(state) == 0)
            {
                throw new InvalidOperationException("The final boundary is armed only during an attempt, before the start is online.");
            }

            long sequence = BoundaryOf(state) + 1;
            if (sequence > FieldMask)
            {
                throw new InvalidOperationException("The start has run out of boundaries.");
            }

            // The new boundary is assigned only once the word holds its sequence: no commit can name it before it is
            // returned, and a commit that names the one it replaces wins only before that change.
            Change(sequence, static (sequence, state) => (state & ~(FieldMask << BoundaryShift)) | (sequence << BoundaryShift));
            var boundary = new Boundary(this, _key, AttemptOf(state), sequence, atNanoseconds, animation, degraded, commitBefore, turnBefore);
            _previous = _armed;
            _armed = boundary;
            return boundary;
        }
    }

    // The steps registered now, from one lookup, which the attempt starts: exactly the plan's, by name, in the plan's order,
    // each registered once, by instance and by name. A step added, removed or registered twice since the plan was made is
    // refused before any step starts.
    private IStartupStep[] Registered()
    {
        IStartupStep[] steps = Validated(ServiceLookup.All<IStartupStep>());
        if (!steps.Select(static step => step.Name).SequenceEqual(_names, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"The registered start steps ({string.Join(", ", steps.Select(static step => step.Name))}) are not the plan's ({string.Join(", ", _names)}).");
        }

        // Each step is of the very type the plan's step was, proven by the same type of source: a step of another type in its
        // name, or one whose source changed or went, is not the plan's.
        for (int index = 0; index < steps.Length; index++)
        {
            if (steps[index].GetType() != _types[index])
            {
                throw new InvalidOperationException($"The registered start step '{_names[index]}' is a {steps[index].GetType().Name}, not the plan's {_types[index].Name}.");
            }

            if (steps[index].Source != _sources[index])
            {
                throw new InvalidOperationException($"The registered start step '{_names[index]}' is proven by {Named(steps[index].Source)}, not the plan's {Named(_sources[index])}.");
            }
        }

        // The permissions to start degraded are the plan's too: one granted, withdrawn or moved since is refused.
        if (Degradable(steps) != _degradable)
        {
            throw new InvalidOperationException("The registered permissions to start degraded are not the plan's.");
        }

        return steps;
    }

    /// <summary>Rejects a cancelled attempt: while it is current and not committed, every result is lost and every handle revoked.</summary>
    /// <param name="handles">The attempt's handles.</param>
    private void Cancel(Evidence[] handles)
    {
        lock (_gate)
        {
            long state = Volatile.Read(ref _state);
            if ((state & CommittedBit) != 0 || AttemptOf(state) != handles[0].Attempt || !ReferenceEquals(_handles, handles))
            {
                return;
            }

            while (true)
            {
                long lost = state;
                foreach (int index in handles.Select(handle => handle.Index).Where(index => (lost & (1L << (LostShift + index))) == 0))
                {
                    Volatile.Write(ref _lost[index], AttemptCancelled);
                    Volatile.Write(ref _described[index], null);
                }

                long next = (state & ~_all) | (_all << LostShift);
                long seen = Interlocked.CompareExchange(ref _state, next, state);
                if (seen == state || (seen & CommittedBit) != 0 || AttemptOf(seen) != handles[0].Attempt)
                {
                    // Done, or a commit won before the cancellation, or a new attempt began.
                    return;
                }

                state = seen;
            }
        }
    }

    /// <summary>
    /// Changes the state word under the gate. A step's report changes it outside the gate at any moment, from any thread, so
    /// the change is made again from the word as it now is until it holds; the attempt and boundary fields it sets change
    /// only under the gate. Only a commit, which a report never makes, refuses the change.
    /// </summary>
    private void Change<T>(T value, Func<T, long, long> next)
    {
        long state = Volatile.Read(ref _state);
        while (true)
        {
            if ((state & CommittedBit) != 0)
            {
                throw new InvalidOperationException("The start was committed while it was being changed.");
            }

            long seen = Interlocked.CompareExchange(ref _state, next(value, state), state);
            if (seen == state)
            {
                return;
            }

            state = seen;
        }
    }

    /// <summary>
    /// Takes a step's report in one atomic change of the state word, with no lock and no allocation, so any thread, the
    /// audio thread included, may report: it counts only while the handle's attempt is current, its step has not been lost
    /// in that attempt and the transition is not committed. A loss marks the step lost for the attempt in the same change.
    /// </summary>
    private bool Report(Evidence handle, bool ready, string? reason, string? described = null)
    {
        long proven = 1L << handle.Index;
        long lost = 1L << (LostShift + handle.Index);
        while (true)
        {
            long state = Volatile.Read(ref _state);
            if ((state & CommittedBit) != 0 || AttemptOf(state) != handle.Attempt || (state & lost) != 0)
            {
                return false;
            }

            if (!ready)
            {
                // Written before the change: when the change loses to a commit, the reason is never read.
                Volatile.Write(ref _lost[handle.Index], reason);
                Volatile.Write(ref _described[handle.Index], described);
            }

            long next = ready ? state | proven : (state & ~proven) | lost;
            if (Interlocked.CompareExchange(ref _state, next, state) == state)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// The final boundary of one attempt, armed only by the owner (<see cref="ArmBoundary"/>): the one thing that can commit
    /// the transition, at or after its moment.
    /// </summary>
    internal sealed class Boundary
    {
        private const int Committed = 1;
        private const int Refused = 2;
        private readonly StartupCoordinator _owner;
        private readonly IFinalAnimation _animation;
        private int _decided;
        private int _outcome;
        private long _animationBehind = long.MaxValue;
        private long _animationGap;
        private bool _animationRefused;
        private bool _turnShown;
        private bool _expired;
        private bool _missed;
        private long _decidedState;
        private long _decidedAt = long.MinValue;

        // A decision that lacked only the final animation's turn on screen: the hit is held until a later cycle decides it
        // (TryCommit), and a commit there releases the hit at that cycle's first frame (_releasedAt).
        private int _waiting;
        private bool _late;
        private long _releasedAt;

        // The wait's proof, kept by the cycles that decide it: the end of the last cycle that found the turn still lacking (the
        // scheduled cycle's first), and whether any later cycle began anywhere but where the one before it ended.
        private long _waitedThrough = long.MinValue;
        private bool _waitBroken;

        /// <summary>
        /// Initializes a new instance of the <see cref="Boundary"/> class. Made only by <see cref="ArmBoundary"/>, which alone
        /// holds the coordinator's key: any other construction is refused.
        /// </summary>
        /// <param name="owner">The coordinator.</param>
        /// <param name="key">The coordinator's own key.</param>
        /// <param name="attempt">The attempt it belongs to.</param>
        /// <param name="sequence">Its place among the boundaries armed.</param>
        /// <param name="atNanoseconds">Its moment, in host nanoseconds of the mixer's cycles.</param>
        /// <param name="animation">The final animation its decision requires on screen.</param>
        /// <param name="degraded">Whether it commits with a step permitted to start degraded unproven or lost.</param>
        /// <param name="commitBefore">The lookup's clock's timestamp from which it can no longer commit; <see cref="long.MaxValue"/> for none.</param>
        /// <param name="turnBefore">The lookup's clock's timestamp until which a decision lacking only the turn waits for it; <see cref="long.MaxValue"/> for no wait.</param>
        /// <exception cref="InvalidOperationException">The key is not the coordinator's.</exception>
        internal Boundary(StartupCoordinator owner, object key, int attempt, long sequence, long atNanoseconds, IFinalAnimation animation, bool degraded, long commitBefore = long.MaxValue, long turnBefore = long.MaxValue)
        {
            ArgumentNullException.ThrowIfNull(owner);
            if (!ReferenceEquals(key, owner._key))
            {
                throw new InvalidOperationException("Only the start's coordinator arms its final boundary.");
            }

            _owner = owner;
            _animation = animation ?? throw new ArgumentNullException(nameof(animation));
            Attempt = attempt;
            Sequence = sequence;
            AtNanoseconds = atNanoseconds;
            Degraded = degraded;
            CommitBefore = commitBefore;
            TurnBefore = degraded ? long.MaxValue : turnBefore;
        }

        /// <summary>Gets the attempt the boundary belongs to.</summary>
        internal int Attempt { get; }

        /// <summary>
        /// Gets a value indicating whether the boundary commits with a step its registration permits to start degraded unproven
        /// or lost (<see cref="ArmDegradedBoundary"/>).
        /// </summary>
        internal bool Degraded { get; }

        /// <summary>Gets the lookup's clock's timestamp from which it can no longer commit; <see cref="long.MaxValue"/> for none.</summary>
        internal long CommitBefore { get; }

        /// <summary>
        /// Gets the lookup's clock's timestamp until which a decision that lacks only the final animation's turn on screen waits
        /// for it; <see cref="long.MaxValue"/> for no wait. A degraded boundary never waits.
        /// </summary>
        internal long TurnBefore { get; }

        /// <summary>
        /// Gets a value indicating whether the boundary's scheduled cycle found every result proven but the final animation's
        /// turn not yet on screen, and the boundary is still undecided: its hit is held, silent, until a later cycle decides it.
        /// </summary>
        internal bool WaitingForTurn => Volatile.Read(ref _waiting) != 0 && Volatile.Read(ref _outcome) == 0;

        /// <summary>
        /// Gets the hit's first frame as it was released, in host nanoseconds of the mixer's cycles: the scheduled sample
        /// (<see cref="AtNanoseconds"/>), or for a late turn the first frame of the cycle that committed it.
        /// </summary>
        internal long ReleaseNanoseconds => Volatile.Read(ref _outcome) == Committed && _late ? _releasedAt : AtNanoseconds;

        /// <summary>Gets a value indicating whether it committed in a later cycle, once a late turn was on screen.</summary>
        internal bool CommittedLate => Volatile.Read(ref _outcome) == Committed && _late;

        /// <summary>Gets a value indicating whether its scheduled cycle held the hit to wait for a late turn; read once decided.</summary>
        internal bool WaitedForTurn => Volatile.Read(ref _outcome) != 0 && Volatile.Read(ref _waiting) != 0;

        /// <summary>
        /// Gets the moment just after the last cycle that found the turn still lacking, in host nanoseconds of the mixer's cycles,
        /// once a boundary that waited is decided; <see cref="long.MinValue"/> for one that never waited.
        /// </summary>
        internal long WaitedThroughNanoseconds => WaitedForTurn ? _waitedThrough : long.MinValue;

        /// <summary>
        /// Gets a value indicating whether the wait was one unbroken run of cycles: each cycle after the scheduled one, the one
        /// that decided it included, began exactly where the cycle before it ended. Read once decided, for a boundary that waited.
        /// </summary>
        internal bool WaitContinuous => WaitedForTurn && !_waitBroken;

        /// <summary>Gets a value indicating whether it was refused because the cycle that decided it came at or after <see cref="CommitBefore"/>.</summary>
        internal bool Expired => Volatile.Read(ref _outcome) == Refused && _expired;

        /// <summary>
        /// Gets a value indicating whether it was refused because the first cycle to reach it started after its moment: the
        /// output skipped the scheduled sample, so no cycle ever held it.
        /// </summary>
        internal bool Missed => Volatile.Read(ref _outcome) == Refused && _missed;

        /// <summary>
        /// Gets the coordinator's state word as the cycle that decided the boundary left it: the steps proven and lost at the
        /// decision, whatever is reported after it. Read once <see cref="IsCommitted"/> or <see cref="IsRefused"/>.
        /// </summary>
        internal long DecidedState => Volatile.Read(ref _decidedState);

        /// <summary>Gets the boundary's moment, in host nanoseconds of the mixer's cycles: the hit's scheduled sample.</summary>
        internal long AtNanoseconds { get; }

        /// <summary>
        /// Gets the transition's moment once the boundary committed, in host nanoseconds of the mixer's cycles: the later of its
        /// scheduled sample (<see cref="AtNanoseconds"/>) and the lookup's clock read in the cycle that decided it, so a cycle
        /// rendered after its moment (an output whose sample clock paused) is never announced before it was decided. A
        /// boundary armed with no commit limit is decided against no clock: its moment is its scheduled sample.
        /// </summary>
        internal long TransitionNanoseconds =>
            Volatile.Read(ref _decidedAt) is var decided && decided != long.MinValue ? Math.Max(ReleaseNanoseconds, FrameClock.Nanoseconds(decided)) : ReleaseNanoseconds;

        /// <summary>
        /// Gets a value indicating whether this boundary was decided and committed the start: the audio cycle that holds its hit
        /// decides it, and the frame that would draw the jitter only reads this.
        /// </summary>
        internal bool IsCommitted => Volatile.Read(ref _outcome) == Committed;

        /// <summary>Gets a value indicating whether this boundary was decided and refused or expired.</summary>
        internal bool IsRefused => Volatile.Read(ref _outcome) == Refused;

        /// <summary>Gets the boundary's place among the boundaries armed.</summary>
        internal long Sequence { get; }

        /// <summary>
        /// Gets how far the latest frame on screen was behind the decision, in nanoseconds; read once the boundary is decided.
        /// </summary>
        internal long AnimationBehindNanoseconds => Volatile.Read(ref _outcome) != 0 ? _animationBehind : long.MaxValue;

        /// <summary>Gets the longest wait between two frames on screen from the finish's plan to the decision, in nanoseconds.</summary>
        internal long AnimationLongestGapNanoseconds => Volatile.Read(ref _outcome) != 0 ? _animationGap : 0;

        /// <summary>Gets how far behind the decision the latest frame on screen was allowed to be, in nanoseconds.</summary>
        internal long AnimationAllowedNanoseconds => _animation.AllowedBehindNanoseconds;

        /// <summary>Gets a value indicating whether the decision saw the plan's coin turn shown finished; read once decided.</summary>
        internal bool AnimationTurnShown => Volatile.Read(ref _outcome) != 0 && _turnShown;

        /// <summary>Gets a value indicating whether the decision refused the boundary because the final animation was not on screen.</summary>
        internal bool AnimationRefused => Volatile.Read(ref _outcome) == Refused && _animationRefused;

        /// <summary>
        /// Gets a value indicating whether the boundary has been decided, committed or expired; a decided boundary never
        /// commits again.
        /// </summary>
        internal bool Decided => Volatile.Read(ref _decided) != 0;

        /// <summary>
        /// Decides the boundary in the mixer cycle that holds its moment: commits the transition when the boundary is still
        /// the current attempt's armed one and every result of its attempt is proven, in one atomic change. The boundary is
        /// decided once: a cycle before its moment decides nothing, the cycle that holds it decides, and a cycle after it
        /// (its moment was missed) expires it. The audio thread's call when the cue's hit would enter the mixer's buffer, so
        /// it neither locks nor allocates.
        /// </summary>
        /// <param name="cycleStartNanoseconds">The cycle's first frame, in host nanoseconds of the mixer's cycles.</param>
        /// <param name="cycleEndNanoseconds">The moment just after the cycle's last frame.</param>
        /// <returns>
        /// <see langword="true"/> only for the one call that committed the transition: never again, and never for a stale,
        /// missed or unproven boundary.
        /// </returns>
        internal bool TryCommit(long cycleStartNanoseconds, long cycleEndNanoseconds)
        {
            if (Volatile.Read(ref _waiting) != 0)
            {
                return Volatile.Read(ref _outcome) == 0 && CommitLate(cycleStartNanoseconds, cycleEndNanoseconds);
            }

            if (cycleEndNanoseconds <= AtNanoseconds || Interlocked.CompareExchange(ref _decided, 1, 0) != 0)
            {
                return false;
            }

            bool committed = false;
            long seen = Volatile.Read(ref _owner._state);
            _missed = cycleStartNanoseconds > AtNanoseconds;
            if (!_missed)
            {
                // Each step that can lose its result without a callback reads it now, so a loss already reported reaches
                // the state word before the commit compares it.
                CheckBeforeCommit();

                // The final animation must be on screen up to the decision: the turn to the THUMP drawn, not a frame owed.
                _animationBehind = _animation.BehindNanoseconds;
                _animationGap = _animation.LongestGapNanoseconds;
                _turnShown = _animation.TurnShown;
                _animationRefused = !_turnShown;
                long expected = _owner._all | ((long)Attempt << AttemptShift) | (Sequence << BoundaryShift);

                // Read last, just before the compare-exchange that commits: a cycle that comes at or after the limit (Denice
                // Audio stalled, or this callback stalled inside the checks above) never commits. The lookup answers a shared
                // service already answered with no lock and nothing allocated, and the clock read is the same. The reading is
                // the decision's moment too, written before the compare-exchange that makes a commit visible, so whoever sees
                // the commit sees it.
                if ((CommitBefore != long.MaxValue || TurnBefore != long.MaxValue) && WaitsForTurn(expected, cycleEndNanoseconds))
                {
                    return false;
                }

                if (_animationRefused || _expired)
                {
                    seen = Volatile.Read(ref _owner._state);
                }
                else if (Degraded)
                {
                    committed = CommitDegraded(expected, out seen);
                }
                else
                {
                    seen = Interlocked.CompareExchange(ref _owner._state, expected | CommittedBit, expected);
                    committed = seen == expected;
                }
            }

            // The word the decision was made on: the one the commit's compare-exchange compared, or the one read at a refusal
            // that compared none; committed, with its committed bit.
            Volatile.Write(ref _decidedState, committed ? seen | CommittedBit : seen);
            Volatile.Write(ref _outcome, committed ? Committed : Refused);
            return committed;
        }

        /// <summary>
        /// Render or frame thread, inside a boundary's decision: each step that can lose its result without a callback reads it,
        /// and reports a loss through its own handle, before the commit compares the state word. Allocation-free while nothing
        /// is lost.
        /// </summary>
        private static void CheckBeforeCommit()
        {
            // The registered steps, got where they are used; the list is the lookup's own, handed back with nothing allocated.
            IReadOnlyList<IStartupStep> steps = ServiceLookup.All<IStartupStep>();
            for (int index = 0; index < steps.Count; index++)
            {
                if (steps[index] is IStartupCommitCheck check)
                {
                    check.CheckBeforeCommit();
                }
            }
        }

        /// <summary>
        /// Reads the clock for the scheduled cycle's decision: whether it came at or after the commit limit, and, when only the
        /// final animation's turn is lacking, with every result proven, the cycle in time and a turn limit not yet passed,
        /// starts the wait for the turn, the hit held, which a later cycle decides (CommitLate). Otherwise writes the
        /// decision's moment when there is a commit limit.
        /// </summary>
        /// <param name="expected">The word an ordinary commit requires: every result proven, this attempt and boundary.</param>
        /// <param name="cycleEndNanoseconds">The moment just after the scheduled cycle's last frame, where the wait's next cycle must begin.</param>
        /// <returns>Whether the decision now waits for the turn.</returns>
        private bool WaitsForTurn(long expected, long cycleEndNanoseconds)
        {
            long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            _expired = CommitBefore != long.MaxValue && now >= CommitBefore;
            if (_animationRefused && !_expired && TurnBefore != long.MaxValue && now < TurnBefore && Volatile.Read(ref _owner._state) == expected)
            {
                _waitedThrough = cycleEndNanoseconds;
                Volatile.Write(ref _waiting, 1);
                return true;
            }

            if (CommitBefore != long.MaxValue)
            {
                Volatile.Write(ref _decidedAt, now);
            }

            return false;
        }

        /// <summary>
        /// Decides a boundary waiting for its late turn, in each cycle after its scheduled one, with the same checks: once the
        /// turn is on screen it commits, the hit released at this cycle's first frame; a result lost meanwhile refuses it, as
        /// does the turn limit passing with the turn still not shown; otherwise it waits on, nothing played. Allocation-free.
        /// </summary>
        /// <param name="cycleStartNanoseconds">The cycle's first frame, in host nanoseconds of the mixer's cycles.</param>
        /// <param name="cycleEndNanoseconds">The moment just after the cycle's last frame.</param>
        /// <returns>Whether this call committed the transition.</returns>
        private bool CommitLate(long cycleStartNanoseconds, long cycleEndNanoseconds)
        {
            // The wait's proof only: a cycle that does not begin where the last waiting one ended (a gap or an overlap) breaks
            // it, whatever is decided.
            if (cycleStartNanoseconds != _waitedThrough)
            {
                _waitBroken = true;
            }

            CheckBeforeCommit();
            bool shown = _animation.TurnShown;
            long expected = _owner._all | ((long)Attempt << AttemptShift) | (Sequence << BoundaryShift);
            long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            long seen = Volatile.Read(ref _owner._state);
            bool inTime = now < TurnBefore;
            if (!shown && inTime && seen == expected)
            {
                _waitedThrough = cycleEndNanoseconds;
                return false;
            }

            _animationBehind = _animation.BehindNanoseconds;
            _animationGap = _animation.LongestGapNanoseconds;
            _turnShown = shown;
            _late = true;
            _releasedAt = cycleStartNanoseconds;
            Volatile.Write(ref _decidedAt, now);
            bool committed = false;
            if (shown && inTime && seen == expected)
            {
                seen = Interlocked.CompareExchange(ref _owner._state, expected | CommittedBit, expected);
                committed = seen == expected;
            }

            // Refused with every result still proven: the turn never came by its limit.
            _animationRefused = !committed && seen == expected;
            Volatile.Write(ref _decidedState, committed ? seen | CommittedBit : seen);
            Volatile.Write(ref _outcome, committed ? Committed : Refused);
            return committed;
        }

        /// <summary>
        /// Commits a degraded boundary: the word must hold this attempt and boundary, every mandatory result proven and none of
        /// them lost; a step permitted to start degraded may hold anything, and a report of its own that races the commit only
        /// makes it compare again. Allocation-free.
        /// </summary>
        /// <param name="expected">The word an ordinary commit requires: every result proven, this attempt and boundary.</param>
        /// <param name="seen">The word the decision was made on: the one committed, or the one that failed the required results.</param>
        /// <returns>Whether this call committed the transition.</returns>
        private bool CommitDegraded(long expected, out long seen)
        {
            long degradable = _owner._degradable | (_owner._degradable << LostShift);
            long required = expected & ~degradable;
            long state = Volatile.Read(ref _owner._state);
            while ((state & ~degradable) == required)
            {
                long compared = Interlocked.CompareExchange(ref _owner._state, state | CommittedBit, state);
                if (compared == state)
                {
                    seen = state;
                    return true;
                }

                state = compared;
            }

            // The word that failed the required mask.
            seen = state;
            return false;
        }
    }

    /// <summary>
    /// The registration's permission for one step of the start's plan to start degraded (#335): registered beside the step, for
    /// the type of exactly one step the plan registers, so only a registration grants it and never a step itself. With it, the
    /// step's result is still required at every boundary but a degraded one, which the owner arms only once the start's
    /// deadline allows it; production grants it to the browser audio step alone.
    /// </summary>
    internal sealed class DegradedPermission
    {
        /// <summary>Initializes a new instance of the <see cref="DegradedPermission"/> class. Made only in a Register method.</summary>
        /// <param name="step">The type of the one registered step it permits.</param>
        /// <param name="descriptions">
        /// The fixed descriptions of a loss the step's evidence may report, which its evidence names when the start goes online
        /// without it; any other reason is written as unproven alone.
        /// </param>
        internal DegradedPermission(Type step, params string[] descriptions)
        {
            Step = step ?? throw new ArgumentNullException(nameof(step));
            Descriptions = Array.AsReadOnly(descriptions ?? []);
        }

        /// <summary>Gets the type of the one registered step it permits.</summary>
        internal Type Step { get; }

        /// <summary>Gets the fixed descriptions of a loss the step's evidence may report, which its unproven evidence names.</summary>
        internal IReadOnlyList<string> Descriptions { get; }
    }

    /// <summary>One step's evidence for one attempt, made only by the coordinator; it never counts again once it reports a loss.</summary>
    private sealed class Evidence(StartupCoordinator owner, int index, int attempt) : IStartupEvidence
    {
        /// <summary>Gets the coordinator the handle reports to.</summary>
        internal StartupCoordinator Owner { get; } = owner;

        /// <summary>Gets the step's place in the plan.</summary>
        internal int Index { get; } = index;

        /// <summary>Gets the attempt the handle belongs to.</summary>
        internal int Attempt { get; } = attempt;

        /// <inheritdoc />
        public void ReportReady() => _ = Owner.Report(this, ready: true, reason: null);

        /// <inheritdoc />
        public void ReportLost(string reason)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            _ = Owner.Report(this, ready: false, reason);
        }

        /// <summary>The step's start failed or was cancelled: its evidence is lost for this attempt, with why.</summary>
        /// <param name="reason">Why, as reported: a failed start's carries the error's own text.</param>
        /// <param name="described">The fixed description an unproven step's evidence names in its place; <see langword="null"/> for the reason itself.</param>
        internal void Failed(string reason, string? described) => _ = Owner.Report(this, ready: false, reason, described);
    }
}
