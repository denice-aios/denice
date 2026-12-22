// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The embedded web server's Diagnostics (<see cref="IApplicationDiagnostics"/>) and its reporting side
/// (<see cref="IApplicationDiagnosticsOwner"/>), one object under both. The supervisor hands it each ready attempt
/// (<see cref="Observe"/>) and it borrows that attempt's host: it records the exact moment the host stops (its Stopping
/// token) and reports <c>webserver.application</c> Down then, and reports it Up only once the host is still live and its
/// application page is ready (<see cref="IBrowserDiagnostics.WhenPageReadyAsync"/>). Both moments are logged with the
/// attempt, the page revision and the clock's timestamp on the run's clock, the outage's two ends a recording is compared
/// with. This lifecycle observation goes on whether or not a script waits; a host that stops once its attempt is detached is
/// the supervisor's own teardown, not a failure. A crash (<see cref="Crash"/>) asks the live attempt's host to fail
/// (<see cref="IRunningApplication.RequestFailure"/>) and its watch keeps that attempt, so it outlives the attempt's
/// detachment and its wait (<see cref="WaitAsync"/>) follows the replacement. Thread-safe. One per process, made only in
/// the assembly's Register method.
/// </summary>
internal sealed class ApplicationDiagnostics : IApplicationDiagnostics, IApplicationDiagnosticsOwner
{
    private readonly Attempts _observed = new();
    private int _attempts;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationDiagnostics"/> class, observing no attempt. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal ApplicationDiagnostics()
    {
    }

    /// <inheritdoc />
    /// <remarks>
    /// The failure is requested under the lock the attempt's detachment takes, so it reaches only a host the supervisor has
    /// not yet begun to tear down; a missing, already failed or stopping host is refused, and nothing is started to fail.
    /// </remarks>
    public RecoveryWatch Crash(CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        return _observed.Current?.Fail() ?? throw new InvalidOperationException("There is no active Denice web-server host to fail.");
    }

    /// <inheritdoc />
    public async Task<RecoveryEvidence> WaitAsync(RecoveryWatch? after, TimeSpan timeout, CancellationToken stopping)
    {
        Watch? watch = after is null ? null : after as Watch ?? throw new ArgumentException("The watch is not one of the web server's.", nameof(after));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        using var deadline = new CancellationTokenSource(timeout, ServiceLookup.Get<TimeProvider>());
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        while (true)
        {
            Attempt? live;
            string missing;
            Task changed;
            lock (_observed.Gate)
            {
                changed = _observed.Next;
                live = Live(watch, out missing);
            }

            try
            {
                if (live is null)
                {
                    await changed.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), both.Token).ConfigureAwait(false);
                }
                else if (await PageAsync(live, changed, both.Token).ConfigureAwait(false) is { } page && IsLive(watch, live))
                {
                    return new RecoveryEvidence(IStatus.WebServerApplication, watch?.Target.FailedAt, page.ReadyAt, live.Revision);
                }
            }
            catch (OperationCanceledException late) when (deadline.IsCancellationRequested && !stopping.IsCancellationRequested)
            {
                throw new TimeoutException(live is null ? missing : late.Message, late);
            }
        }
    }

    /// <inheritdoc />
    public IDisposable Observe(IRunningApplication host, long pageRevision)
    {
        ArgumentNullException.ThrowIfNull(host);
        var attempt = new Attempt(_observed, host, pageRevision, Interlocked.Increment(ref _attempts));
        _observed.Current = attempt;
        attempt.Start();
        _observed.Changed();
        return attempt;
    }

    // The live attempt's page readiness, or null when the attempts changed first; the page's wait ends with the round.
    private static async Task<PageReadiness?> PageAsync(Attempt live, Task changed, CancellationToken stopping)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        Task<PageReadiness> page = ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(live.Revision, round.Token);
        try
        {
            // Stopped first, the page's wait ends with the condition the page still needs as its message.
            Task first = await Task.WhenAny(page, changed.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), round.Token)).ConfigureAwait(false);
            return first == page || stopping.IsCancellationRequested ? await page.ConfigureAwait(false) : null;
        }
        finally
        {
            await round.CancelAsync().ConfigureAwait(false);
            await ((Task)page).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // The attempt whose page the wait needs next, or null with the condition still missing: after a crash, the watched
    // host's loss and a replacement; without one, an active host; and in both, a host that has not failed since. Called
    // under the lock.
    private Attempt? Live(Watch? watch, out string missing)
    {
        if (watch is { Target.FailedAt: null })
        {
            missing = string.Create(CultureInfo.InvariantCulture, $"the loss of the web-server host it asked to fail (attempt {watch.Target.Number})");
            return null;
        }

        Attempt? current = _observed.Current;
        if (current is null || ReferenceEquals(current, watch?.Target) || current.FailedAt is not null || current.Detached)
        {
            missing = watch is null ? "an active web-server host" : "a replacement web-server host";
            return null;
        }

        missing = string.Empty;
        return current;
    }

    // Whether the attempt whose page is ready is still the one the wait needs.
    private bool IsLive(Watch? watch, Attempt live)
    {
        lock (_observed.Gate)
        {
            return ReferenceEquals(Live(watch, out _), live);
        }
    }

    /// <summary>
    /// The observed attempts' shared state: the one lock every attempt's observation and every crash take, the current
    /// attempt, and the signal that wakes every wait to look again. Not a service: the Diagnostics object's own.
    /// </summary>
    private sealed class Attempts
    {
        private Attempt? _current;
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the lock (a host's stop may run its callbacks on the thread that asked it to fail, which holds it).</summary>
        internal Lock Gate { get; } = new();

        /// <summary>Gets or sets the attempt observed now, or null.</summary>
        internal Attempt? Current
        {
            get
            {
                lock (Gate)
                {
                    return _current;
                }
            }

            set
            {
                lock (Gate)
                {
                    _current = value;
                }
            }
        }

        /// <summary>Gets the signal of the next change; read under <see cref="Gate"/> with the state it goes with.</summary>
        internal Task Next
        {
            get
            {
                lock (Gate)
                {
                    return _changed.Task;
                }
            }
        }

        /// <summary>An attempt was observed, failed, became Up or was detached: every wait looks again.</summary>
        internal void Changed()
        {
            TaskCompletionSource changed;
            lock (Gate)
            {
                changed = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _ = changed.TrySetResult();
        }

        /// <summary>The supervisor detached an attempt: it is no longer the current one.</summary>
        /// <param name="attempt">The attempt.</param>
        internal void Detached(Attempt attempt)
        {
            lock (Gate)
            {
                if (ReferenceEquals(_current, attempt))
                {
                    _current = null;
                }
            }

            Changed();
        }
    }

    /// <summary>
    /// One observed attempt, and the supervisor's handle on it: its borrowed host, its page revision, its number, and what
    /// was observed of it, under the attempts' one lock. Disposing it detaches the observation; the host stays the supervisor's, and a crash's
    /// watch on it stays.
    /// </summary>
    private sealed class Attempt : IDisposable
    {
        private readonly CancellationTokenSource _ending = new();
        private readonly CancellationToken _ended;
        private readonly Attempts _observed;
        private readonly Lock _gate;
        private readonly IRunningApplication _host;
        private CancellationTokenRegistration _loss;
        private long? _failedAt;
        private bool _detached;

        /// <summary>Initializes a new instance of the <see cref="Attempt"/> class.</summary>
        /// <param name="observed">The observed attempts' shared state.</param>
        /// <param name="host">The attempt's running host, borrowed from the supervisor.</param>
        /// <param name="revision">The page revision the supervisor published for it.</param>
        /// <param name="number">The attempt's number, counted from 1.</param>
        internal Attempt(Attempts observed, IRunningApplication host, long revision, int number)
        {
            _observed = observed;
            _gate = observed.Gate;
            _host = host;
            Revision = revision;
            Number = number;
            _ended = _ending.Token;
        }

        /// <summary>Gets the page revision the supervisor published for it.</summary>
        internal long Revision { get; }

        /// <summary>Gets the attempt's number, counted from 1.</summary>
        internal int Number { get; }

        /// <summary>Gets when the host's loss was observed, or null.</summary>
        internal long? FailedAt
        {
            get
            {
                lock (_gate)
                {
                    return _failedAt;
                }
            }
        }

        /// <summary>Gets a value indicating whether the supervisor detached the attempt.</summary>
        internal bool Detached
        {
            get
            {
                lock (_gate)
                {
                    return _detached;
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_gate)
            {
                if (_detached)
                {
                    return;
                }

                _detached = true;
            }

            // Outside the lock: a stop's callback running now may be waiting for it.
            _loss.Dispose();
            _ending.Cancel();
            _ending.Dispose();
            _observed.Detached(this);
        }

        /// <summary>Starts observing: the host's stop, and the page's readiness.</summary>
        internal void Start()
        {
            lock (_gate)
            {
                // A host already stopping reports its loss at once, under this lock.
                _loss = _host.Stopping.Register(Lost);
            }

            _ = WatchReadinessAsync();
        }

        /// <summary>
        /// Asks the host to fail, unless it is detached, failed or stopping already: the watch is armed first, and disposed
        /// when the request fails.
        /// </summary>
        /// <returns>The watch, or null when there is no live host to fail.</returns>
        internal Watch? Fail()
        {
            lock (_gate)
            {
                if (_detached || _failedAt is not null || _host.Stopping.IsCancellationRequested)
                {
                    return null;
                }

                var watch = new Watch(this);
                try
                {
                    _host.RequestFailure();
                }
                catch
                {
                    watch.Dispose();
                    throw;
                }

                return watch;
            }
        }

        // The attempt's lifecycle: once its page is ready while its host is live and observed, webserver.application is Up.
        private async Task WatchReadinessAsync()
        {
            PageReadiness page;
            try
            {
                page = await ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(Revision, _ended).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_ended.IsCancellationRequested)
            {
                return;
            }

            lock (_gate)
            {
                if (_detached || _failedAt is not null || _host.Stopping.IsCancellationRequested)
                {
                    return;
                }

                Line("ready", page.ReadyAt);
                ServiceLookup.Get<IStatus>().Report(IStatus.WebServerApplication, PartState.Up, string.Create(CultureInfo.InvariantCulture, $"attempt {Number} serves page revision {Revision}, and the page is ready"));
            }

            _observed.Changed();
        }

        // The host stopped: the moment is its loss, and webserver.application is Down; a detached attempt's stop is the
        // supervisor's own teardown, not a failure.
        private void Lost()
        {
            long at = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            lock (_gate)
            {
                if (_detached || _failedAt is not null)
                {
                    return;
                }

                _failedAt = at;
                Line("failed", at);
                ServiceLookup.Get<IStatus>().Report(IStatus.WebServerApplication, PartState.Down, string.Create(CultureInfo.InvariantCulture, $"the web-server host of attempt {Number} stopped"));
            }

            _observed.Changed();
        }

        private void Line(string text, long at) =>
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{IStatus.WebServerApplication} {text} attempt={Number} revision={Revision} timestamp={at} ms={ServiceLookup.Get<IRunClock>().MillisecondsAt(at)}"));
    }

    /// <summary>A crash's watch: the attempt it asked to fail. It holds no resource: the attempt's observation is the supervisor's handle.</summary>
    /// <param name="target">The attempt the crash asked to fail.</param>
    private sealed class Watch(Attempt target) : RecoveryWatch
    {
        /// <summary>Gets the attempt the crash asked to fail.</summary>
        internal Attempt Target => target;

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
        }
    }
}
