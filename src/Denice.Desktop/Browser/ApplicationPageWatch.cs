// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The application page's readiness and its <c>webengine.page</c> status, as the browser's watch
/// (<see cref="GraphicsStatusWatch"/>) observes them on the browser's thread, and the waits for it
/// (<see cref="IBrowserDiagnostics.WhenPageReadyAsync"/>) from any thread. A revision is ready once its page is loaded, its
/// own screen connection is present, fresh frames have flowed for a second and its page check answered; that readiness
/// lasts until the page, its connection or the graphics drawing it are lost. Every wait for a revision shares the one
/// readiness the watch pursues. <c>webengine.page</c> is Up when a revision is ready, and Down when its renderer ends or its
/// requested load fails (the page follower reports it as it falls back) or its screen connection closes after it was made;
/// nothing is reported before then. A wait may also ask for the page shown now to be ready from a check that answered after
/// a moment (<see cref="WhenReadyAfterAsync"/>), as the graphics wait does after a graphics loss. Thread-safe.
/// One per process, as the browser is, made only in the assembly's Register method.
/// </summary>
internal sealed class ApplicationPageWatch
{
    private readonly Lock _gate = new();
    private readonly Dictionary<long, TaskCompletionSource<PageReadiness>> _waits = [];
    private readonly List<(long After, TaskCompletionSource<PageReadiness> Wait)> _later = [];
    private PageReadiness? _ready;
    private long _revision;
    private string _missing = "an application page shown";
    private PartState? _reported;
    private long? _freshAfter;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationPageWatch"/> class: no application page shown. Made only in
    /// the assembly's Register method.
    /// </summary>
    internal ApplicationPageWatch()
    {
    }

    /// <summary>Gets a value indicating whether the current revision is ready.</summary>
    internal bool IsReady
    {
        get
        {
            lock (_gate)
            {
                return _ready is not null;
            }
        }
    }

    /// <summary>Gets the current revision's readiness; null while it is not ready. Reads without the lock: safe on the audio thread.</summary>
    internal PageReadiness? Current => Volatile.Read(ref _ready);

    /// <summary>
    /// Gets a value indicating whether the ready page is wanted checked again (<see cref="WantFresh"/>): its readiness is from
    /// a check that answered at or before the wanted moment.
    /// </summary>
    internal bool FreshWanted
    {
        get
        {
            lock (_gate)
            {
                return _freshAfter is { } after && _ready is { } ready && ready.ReadyAt <= after;
            }
        }
    }

    /// <summary>
    /// Wants the page shown ready from a check that answers after a moment, without forcing it down: the graphics watch checks
    /// a ready page again where it stands. Nothing is wanted when its readiness already is from after it.
    /// </summary>
    /// <param name="after">The moment, the clock's timestamp.</param>
    internal void WantFresh(long after)
    {
        lock (_gate)
        {
            if (_ready is { } ready && ready.ReadyAt > after)
            {
                return;
            }

            _freshAfter = after;
        }
    }

    /// <summary>Waits until a revision's page is ready: at once when it is ready now.</summary>
    /// <param name="pageRevision">The revision.</param>
    /// <param name="stopping">Ends the wait, with the condition still missing as its message.</param>
    /// <returns>The readiness.</returns>
    internal async Task<PageReadiness> WhenReadyAsync(long pageRevision, CancellationToken stopping)
    {
        Task<PageReadiness> ready;
        lock (_gate)
        {
            if (_ready is { } now && now.PageRevision == pageRevision)
            {
                return now;
            }

            if (!_waits.TryGetValue(pageRevision, out TaskCompletionSource<PageReadiness>? wait))
            {
                wait = new TaskCompletionSource<PageReadiness>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waits.Add(pageRevision, wait);
            }

            ready = wait.Task;
        }

        try
        {
            return await ready.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw new OperationCanceledException(Missing(pageRevision), stopping);
        }
    }

    /// <summary>
    /// Waits until the page shown now, whatever its revision, is ready from a check that answered after a moment: at once
    /// when it is ready now from such a check. A readiness from before the moment (the page's state before a loss the browser
    /// has not yet taken in) never answers it.
    /// </summary>
    /// <param name="after">The moment, the clock's timestamp.</param>
    /// <param name="stopping">Ends the wait, with the condition the page shown still needs as its message.</param>
    /// <returns>The readiness.</returns>
    internal async Task<PageReadiness> WhenReadyAfterAsync(long after, CancellationToken stopping)
    {
        var wait = new TaskCompletionSource<PageReadiness>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_ready is { } now && now.ReadyAt > after)
            {
                return now;
            }

            _later.Add((after, wait));
        }

        try
        {
            return await wait.Task.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            long revision;
            lock (_gate)
            {
                _ = _later.RemoveAll(later => ReferenceEquals(later.Wait, wait));
                revision = _revision;
            }

            throw new OperationCanceledException(Missing(revision), stopping);
        }
    }

    /// <summary>The page the watch pursues changed (another revision, browser or connection): its readiness ends.</summary>
    /// <param name="pageRevision">The application-page revision now requested; 0 for none.</param>
    internal void Changed(long pageRevision)
    {
        lock (_gate)
        {
            Volatile.Write(ref _ready, null);
            _revision = pageRevision;

            // A wait for an older revision is never answered now; it ends with its caller's stop.
            foreach (long older in _waits.Keys.Where(revision => revision < pageRevision).ToList())
            {
                _ = _waits.Remove(older);
            }
        }
    }

    /// <summary>The graphics drawing the page were lost: its readiness ends.</summary>
    internal void Lost()
    {
        lock (_gate)
        {
            Volatile.Write(ref _ready, null);
        }
    }

    /// <summary>Notes the condition the current revision still needs, for a wait that ends before it is ready.</summary>
    /// <param name="missing">The condition, in words.</param>
    internal void Needs(string missing)
    {
        lock (_gate)
        {
            _missing = missing;
        }
    }

    /// <summary>The current revision's page check answered: it is ready, its waits complete and the page is Up.</summary>
    /// <param name="pageRevision">The revision.</param>
    /// <param name="at">When its check answered, the clock's timestamp.</param>
    internal void Ready(long pageRevision, long at)
    {
        var ready = new PageReadiness(pageRevision, at);
        TaskCompletionSource<PageReadiness>? wait;
        List<TaskCompletionSource<PageReadiness>> later;
        lock (_gate)
        {
            Volatile.Write(ref _ready, ready);
            if (_freshAfter is { } after && at > after)
            {
                _freshAfter = null;
            }

            _ = _waits.Remove(pageRevision, out wait);
            later = [.. _later.Where(item => item.After < at).Select(item => item.Wait)];
            _ = _later.RemoveAll(item => item.After < at);
        }

        Report(PartState.Up, string.Create(CultureInfo.InvariantCulture, $"page revision {pageRevision} loaded, connected, drawing and answering"));
        _ = wait?.TrySetResult(ready);
        foreach (TaskCompletionSource<PageReadiness> each in later)
        {
            _ = each.TrySetResult(ready);
        }
    }

    /// <summary>The current application page failed: Down, with why.</summary>
    /// <param name="reason">Why, as the status line gives it.</param>
    internal void Down(string reason)
    {
        lock (_gate)
        {
            Volatile.Write(ref _ready, null);
        }

        Report(PartState.Down, reason);
    }

    // The condition a revision still needs: the watch's for the current one; being shown for any other.
    private string Missing(long pageRevision)
    {
        lock (_gate)
        {
            if (pageRevision == _revision)
            {
                return _missing;
            }

            string shown = _revision == 0 ? "no application page" : string.Create(CultureInfo.InvariantCulture, $"page revision {_revision}");
            return string.Create(CultureInfo.InvariantCulture, $"page revision {pageRevision} shown (the browser shows {shown})");
        }
    }

    // Reports a change of webengine.page's state once.
    private void Report(PartState state, string reason)
    {
        if (_reported != state)
        {
            _reported = state;
            ServiceLookup.Get<IStatus>().Report(IStatus.WebEnginePage, state, reason);
        }
    }
}
