// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The embedded web server's Diagnostics reporting side (<see cref="IApplicationDiagnosticsOwner"/>). The supervisor hands
/// it each ready attempt (<see cref="Observe"/>) and it borrows that attempt's host: it records the exact moment the host
/// stops (its Stopping token) and reports <c>webserver.application</c> Down then, and reports it Up only once the host is
/// still live and its application page is ready (<see cref="IBrowserDiagnostics.WhenPageReadyAsync"/>). Both moments are
/// logged with the attempt, the page revision and the clock's timestamp on the run's clock, the outage's two ends a
/// recording is compared with. This lifecycle observation goes on whether or not a script waits; a host that stops once
/// its attempt is detached is the supervisor's own teardown, not a failure. Thread-safe. One per process, made only in the
/// assembly's Register method.
/// </summary>
internal sealed class ApplicationDiagnostics : IApplicationDiagnosticsOwner
{
    private int _attempts;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationDiagnostics"/> class, observing no attempt. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal ApplicationDiagnostics()
    {
    }

    /// <inheritdoc />
    public IDisposable Observe(IRunningApplication host, long pageRevision)
    {
        ArgumentNullException.ThrowIfNull(host);
        var attempt = new Attempt(host, pageRevision, Interlocked.Increment(ref _attempts));
        attempt.Start();
        return attempt;
    }

    /// <summary>
    /// One observed attempt, and the supervisor's handle on it: its borrowed host, its page revision, its number, and what
    /// was observed of it. Disposing it detaches the observation; the host stays the supervisor's.
    /// </summary>
    private sealed class Attempt : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _ending = new();
        private readonly CancellationToken _ended;
        private readonly IRunningApplication _host;
        private readonly long _revision;
        private readonly int _number;
        private CancellationTokenRegistration _loss;
        private long? _failedAt;
        private bool _detached;

        /// <summary>Initializes a new instance of the <see cref="Attempt"/> class.</summary>
        /// <param name="host">The attempt's running host, borrowed from the supervisor.</param>
        /// <param name="revision">The page revision the supervisor published for it.</param>
        /// <param name="number">The attempt's number, counted from 1.</param>
        internal Attempt(IRunningApplication host, long revision, int number)
        {
            _host = host;
            _revision = revision;
            _number = number;
            _ended = _ending.Token;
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

        // The attempt's lifecycle: once its page is ready while its host is live and observed, webserver.application is Up.
        private async Task WatchReadinessAsync()
        {
            PageReadiness page;
            try
            {
                page = await ServiceLookup.Get<IBrowserDiagnostics>().WhenPageReadyAsync(_revision, _ended).ConfigureAwait(false);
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
                ServiceLookup.Get<IStatus>().Report(IStatus.WebServerApplication, PartState.Up, string.Create(CultureInfo.InvariantCulture, $"attempt {_number} serves page revision {_revision}, and the page is ready"));
            }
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
                ServiceLookup.Get<IStatus>().Report(IStatus.WebServerApplication, PartState.Down, string.Create(CultureInfo.InvariantCulture, $"the web-server host of attempt {_number} stopped"));
            }
        }

        private void Line(string text, long at) =>
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{IStatus.WebServerApplication} {text} attempt={_number} revision={_revision} timestamp={at} ms={ServiceLookup.Get<IRunClock>().MillisecondsAt(at)}"));
    }
}
