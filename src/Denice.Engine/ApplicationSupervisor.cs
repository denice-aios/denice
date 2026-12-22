// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// Runs one application server attempt at a time and keeps it running: a failed start is retried after 250 ms, 500 ms,
/// 1 s, 2 s and then every 5 s. A running server is checked every second: it is replaced at that check once it has
/// stopped, and replaced after <see cref="MissedProbeLimit"/> failed health probes in a row (a probe fails when it takes
/// longer than one second, cannot connect, or does not answer "ready"); any probe that answers ready resets the count.
/// Each missed probe is reported to the note callback with its count.
/// Every start attempt and transition publishes a new <see cref="ApplicationPageState"/> revision. The supervisor owns the
/// session's attached WebSocket endpoints, which every attempt serves. Its attempts come from the registered
/// <see cref="IApplicationHost"/>, and its limits, probes and back-off run on the lookup's clock; it is made by the
/// registered <see cref="ApplicationSessionMaker"/>. Each ready attempt is handed to the web server's Diagnostics
/// (<see cref="IApplicationDiagnosticsOwner.Observe"/>) until it ends, before its teardown, so a Diagnostics crash stops
/// only the live host and DENICE's own closing is never a failure; a failed start, a stopped server or the missed-probe limit
/// reports <c>webserver.application</c> Down to the status door.
/// </summary>
public sealed class ApplicationSupervisor : IApplicationSession, IDisposable
{
    /// <summary>The number of failed health probes in a row after which a running server is replaced.</summary>
    internal const int MissedProbeLimit = 3;
    private const int Created = 0;
    private const int Running = 1;
    private const int Stopping = 2;
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    private static readonly TimeSpan AttemptLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TeardownLimit = TimeSpan.FromSeconds(10);
    private readonly Action<Uri>? _ready;
    private readonly Action<string>? _note;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _publish = new();
    private readonly ApplicationEndpoints _endpoints = new();
    private ApplicationPageState _state = new(0, null, null);
    private int _phase;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationSupervisor"/> class that has not started. Made only in the
    /// assembly's Register method, by the <see cref="ApplicationSessionMaker"/> it registers.
    /// </summary>
    /// <param name="ready">Called with each newly ready address, on a worker thread.</param>
    /// <param name="note">Called with each missed health probe's explanation, on a worker thread.</param>
    internal ApplicationSupervisor(Action<Uri>? ready, Action<string>? note)
    {
        _ready = ready;
        _note = note;
    }

    /// <inheritdoc />
    public Uri StartupPage => Engine.StartupPage.Address;

    /// <inheritdoc />
    public ApplicationPageState State => Volatile.Read(ref _state);

    /// <inheritdoc />
    public Task Stopped => _stopped.Task;

    /// <inheritdoc />
    public void Start()
    {
        if (Interlocked.CompareExchange(ref _phase, Running, Created) != Created)
        {
            return;
        }

        _ = Task.Run(() => SuperviseAsync(_stop.Token), CancellationToken.None).ContinueWith(
            finished =>
            {
                if (finished.Exception is { } failure)
                {
                    _stopped.TrySetException(failure.InnerExceptions);
                }
                else
                {
                    _stopped.TrySetResult();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <inheritdoc />
    public void RequestStop()
    {
        int previous = Interlocked.Exchange(ref _phase, Stopping);
        lock (_publish)
        {
            if (!_disposed)
            {
                _stop.Cancel();
            }
        }

        if (previous == Created)
        {
            _stopped.TrySetResult();
        }
    }

    /// <inheritdoc />
    public IDisposable Attach(ApplicationEndpoint endpoint) => _endpoints.Attach(endpoint);

    /// <summary>Stops the session if needed, and releases the stop signal once the supervisor has finished.</summary>
    public void Dispose()
    {
        RequestStop();
        if (_stopped.Task.IsCompleted)
        {
            lock (_publish)
            {
                _stop.Dispose();
                _disposed = true;
            }
        }
    }

    private async Task SuperviseAsync(CancellationToken stop)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            Publish(null, State.Error, stop);
            await RunAttemptAsync(() => failures = 0, stop).ConfigureAwait(false);
            try
            {
                await Task.Delay(Backoff[Math.Min(failures, Backoff.Length - 1)], ServiceLookup.Get<TimeProvider>(), stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            failures++;
        }
    }

    /// <summary>Runs one attempt until it fails or the session stops, publishes it unavailable, then tears it down.</summary>
    private async Task RunAttemptAsync(Action becameReady, CancellationToken stop)
    {
        IRunningApplication? server = null;
        string error;
        try
        {
            using (var limit = new CancellationTokenSource(AttemptLimit, ServiceLookup.Get<TimeProvider>()))
            using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token))
            {
                server = await ServiceLookup.Get<IApplicationHost>().StartAsync(_endpoints, attempt.Token).ConfigureAwait(false);
            }

            error = await ServeAsync(server, becameReady, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            error = "DENICE is closing.";
        }
        catch (OperationCanceledException)
        {
            error = "The DENICE server did not start within ten seconds.";
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            error = "The DENICE server could not start: " + failure.Message;
        }

        // A failed start, a stop or the missed-probe limit is the web server Down; DENICE closing is not a failure.
        if (!stop.IsCancellationRequested)
        {
            ServiceLookup.Get<IStatus>().Report(IStatus.WebServerApplication, PartState.Down, error);
        }

        Publish(null, error, stop);
        if (server is not null)
        {
            await TearDownAsync(server, stop).ConfigureAwait(false);
        }
    }

    private async Task<string> ServeAsync(IRunningApplication server, Action becameReady, CancellationToken stop)
    {
        if (!await server.ProbeAsync(ProbeTimeout, stop).ConfigureAwait(false))
        {
            return "The DENICE server started but did not answer its health check.";
        }

        if (!Publish(server.Address, null, stop, out long revision))
        {
            return await WatchAsync(server, stop).ConfigureAwait(false);
        }

        becameReady();
        _ready?.Invoke(server.Address);

        // The web server's Diagnostics observes the ready attempt until it ends, before its teardown.
        using IDisposable observed = ServiceLookup.Get<IApplicationDiagnosticsOwner>().Observe(server, revision);
        return await WatchAsync(server, stop).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks the server every second until it must be replaced: at once when it has stopped, or after
    /// <see cref="MissedProbeLimit"/> failed probes in a row; a probe that answers ready resets the count.
    /// </summary>
    private async Task<string> WatchAsync(IRunningApplication server, CancellationToken stop)
    {
        int missed = 0;
        while (true)
        {
            await Task.Delay(ProbeInterval, ServiceLookup.Get<TimeProvider>(), stop).ConfigureAwait(false);

            // A stopped server, including one that stopped while it was probed, is a definite failure, not a stall.
            bool answered = !server.Stopping.IsCancellationRequested && await server.ProbeAsync(ProbeTimeout, stop).ConfigureAwait(false);
            if (server.Stopping.IsCancellationRequested)
            {
                return "The DENICE server stopped. Restarting it.";
            }

            if (answered)
            {
                missed = 0;
                continue;
            }

            missed++;
            _note?.Invoke(string.Create(
                CultureInfo.InvariantCulture,
                $"The DENICE server at {server.Address} missed a health check ({missed} of {MissedProbeLimit} in a row before it is restarted)."));
            if (missed == MissedProbeLimit)
            {
                return "The DENICE server stopped answering. Restarting it.";
            }
        }
    }

    private async Task TearDownAsync(IRunningApplication server, CancellationToken stop)
    {
        // A server that cannot finish teardown must not be followed by an overlapping second server: the session ends.
        Task disposed = server.DisposeAsync().AsTask();
        if (await Task.WhenAny(disposed, Task.Delay(TeardownLimit, ServiceLookup.Get<TimeProvider>(), CancellationToken.None)).ConfigureAwait(false) != disposed)
        {
            const string Message = "The DENICE server did not stop within ten seconds.";
            Publish(null, Message, stop);
            throw new TimeoutException(Message);
        }

        await disposed.ConfigureAwait(false);
    }

    /// <summary>Publishes the next revision unless the session is stopping; a ready state is never published after a stop.</summary>
    private void Publish(Uri? address, string? error, CancellationToken stop) => _ = Publish(address, error, stop, out _);

    /// <summary>Publishes the next revision unless the session is stopping, and gives the revision published.</summary>
    private bool Publish(Uri? address, string? error, CancellationToken stop, out long revision)
    {
        lock (_publish)
        {
            revision = Volatile.Read(ref _state).Revision;
            if (stop.IsCancellationRequested)
            {
                return false;
            }

            revision++;
            Volatile.Write(ref _state, new ApplicationPageState(revision, address, error));
            return true;
        }
    }
}
