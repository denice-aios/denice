// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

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

    private const int LostShift = 15;
    private const int AttemptShift = 30;
    private const int BoundaryShift = 45;
    private const long FieldMask = (1L << 15) - 1;
    private const long CommittedBit = 1L << 62;

    private readonly string[] _names;
    private readonly string?[] _lost;
    private readonly long _all;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource<OnlineEvent> _online = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Action<long>> _followers = [];
    private readonly object _key = new();
    private readonly Guid _run;
    private OnlineEvent? _published;

    private Evidence[] _handles = [];
    private long _state;
    private Boundary? _armed;
    private Boundary? _previous;
    private long _onlineAt;

    private StartupCoordinator(IStartupStep[] steps, Guid run)
    {
        _run = run;
        _names = Array.ConvertAll(steps, step => step.Name);
        _lost = new string?[steps.Length];
        _all = (1L << steps.Length) - 1;
    }

    /// <inheritdoc />
    public Task<OnlineEvent> WhenOnline => _online.Task;

    /// <inheritdoc />
    public string? WaitingFor
    {
        get
        {
            lock (_gate)
            {
                long state = Volatile.Read(ref _state);
                if ((state & CommittedBit) != 0)
                {
                    return null;
                }

                if (AttemptOf(state) == 0)
                {
                    return "the start has not begun";
                }

                // A lost step is what the attempt lacks before any step still unproven: the loss ended it.
                for (int index = 0; index < _names.Length; index++)
                {
                    if ((state & (1L << index)) == 0 && (state & (1L << (LostShift + index))) != 0 && Volatile.Read(ref _lost[index]) is { } reason)
                    {
                        return $"{_names[index]} ({reason})";
                    }
                }

                for (int index = 0; index < _names.Length; index++)
                {
                    if ((state & (1L << index)) == 0)
                    {
                        return _names[index];
                    }
                }

                return BoundaryOf(state) == 0 ? "the final boundary to be planned" : "the final boundary";
            }
        }
    }

    /// <summary>Gets a value indicating whether a step of the current attempt has lost its result: the attempt can no longer commit.</summary>
    internal bool IsLost => ((Volatile.Read(ref _state) >> LostShift) & FieldMask) != 0;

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

    /// <summary>Gets the current attempt; 0 before the first.</summary>
    internal int Attempt => AttemptOf(Volatile.Read(ref _state));

    /// <summary>
    /// Makes the coordinator over the steps registered now, read from the lookup itself: their names, in order, are its
    /// whole plan, frozen from here on. No caller supplies them.
    /// </summary>
    /// <param name="run">The run whose start it coordinates: its online event names it.</param>
    /// <returns>The coordinator, before its first attempt.</returns>
    /// <exception cref="InvalidOperationException">The registered steps are none, too many, or register a step twice or under an empty name.</exception>
    internal static StartupCoordinator Create(Guid run) => new(Validated(ServiceLookup.All<IStartupStep>()), run);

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
    /// The registered steps are not exactly the plan's: one was added, removed, or registered twice.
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
                static (task, held) => ((Evidence)held!).Failed(task.IsCanceled ? "its start was cancelled" : $"failed: {task.Exception!.GetBaseException().Message}"),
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
    /// <returns>The boundary, the one thing that can commit the transition.</returns>
    /// <exception cref="InvalidOperationException">No attempt has begun, the transition is committed, or boundaries have run out.</exception>
    internal Boundary ArmBoundary(long atNanoseconds, IFinalAnimation animation)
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
            var boundary = new Boundary(this, _key, AttemptOf(state), sequence, atNanoseconds, animation);
            _previous = _armed;
            _armed = boundary;
            return boundary;
        }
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
    /// Publishes the committed transition to its observers, off the audio thread; nothing before the commit, and the same
    /// event every time after it.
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
                // The word committed with the sequence of the boundary armed last, or of the one before it when that one won
                // just before the word took the new sequence (then the re-arm failed and the new one was never assigned).
                long sequence = BoundaryOf(state);
                Boundary winner = _armed?.Sequence == sequence ? _armed : _previous!;
                at = _onlineAt = winner.AtNanoseconds;
                told = [.. _followers];
                _followers.Clear();
                string[] evidence = [.. Registered().Select(static step => step.Proof)];
                _published = new OnlineEvent(_run, winner.Attempt, winner.AtNanoseconds, Array.AsReadOnly(_names), Array.AsReadOnly(evidence));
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

    private static int AttemptOf(long state) => (int)((state >> AttemptShift) & FieldMask);

    private static long BoundaryOf(long state) => (state >> BoundaryShift) & FieldMask;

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
                    Volatile.Write(ref _lost[index], "the attempt was cancelled");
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
    private bool Report(Evidence handle, bool ready, string? reason)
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
        /// <exception cref="InvalidOperationException">The key is not the coordinator's.</exception>
        internal Boundary(StartupCoordinator owner, object key, int attempt, long sequence, long atNanoseconds, IFinalAnimation animation)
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
        }

        /// <summary>Gets the attempt the boundary belongs to.</summary>
        internal int Attempt { get; }

        /// <summary>Gets the boundary's moment, in host nanoseconds of the mixer's cycles.</summary>
        internal long AtNanoseconds { get; }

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
            if (cycleEndNanoseconds <= AtNanoseconds || Interlocked.CompareExchange(ref _decided, 1, 0) != 0)
            {
                return false;
            }

            bool committed = false;
            if (cycleStartNanoseconds <= AtNanoseconds)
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
                committed = !_animationRefused && Interlocked.CompareExchange(ref _owner._state, expected | CommittedBit, expected) == expected;
            }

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
        /// <param name="reason">Why.</param>
        internal void Failed(string reason) => _ = Owner.Report(this, ready: false, reason);
    }
}
