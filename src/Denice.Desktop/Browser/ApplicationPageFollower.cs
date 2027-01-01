// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// Keeps the one browser on the application session's current page: the bundled startup page while the server is
/// unavailable, the application page when a new ready revision appears (its address carries that revision,
/// <see cref="ApplicationPageRevision"/>), and back to the startup page with a retry when
/// the application page fails to load. Called on the desktop's main thread after every browser pump; it never waits.
/// </summary>
internal sealed class ApplicationPageFollower
{
    /// <summary>The longest a page's load, or a page's Web Audio repair, may take before it counts as failed.</summary>
    internal static readonly TimeSpan LoadDeadline = TimeSpan.FromSeconds(15);

    /// <summary>The first wait before a failed page, or a failed Web Audio repair, is tried again.</summary>
    internal static readonly TimeSpan FirstPageRetry = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between tries, each wait twice the one before.</summary>
    internal static readonly TimeSpan LongestPageRetry = TimeSpan.FromSeconds(5);

    /// <summary>The text the startup page shows when it first loads, without a fragment.</summary>
    private const string StartingStatus = "DENICE is starting.";
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private readonly long _created;
    private long _lastPoll = long.MinValue;
    private long _navigated;
    private long _startupFailing = -1;
    private long _retryAt = -1;
    private long _applicationRevision = -1;
    private TimeSpan _pageRetry = FirstPageRetry;
    private bool _onApplication;
    private bool _awaitingLoad = true;
    private string _status = StartingStatus;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationPageFollower"/> class over the desktop's browser, started on
    /// the session's <see cref="IApplicationSession.StartupPage"/>.
    /// </summary>
    internal ApplicationPageFollower()
    {
        _created = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _navigated = _created;
    }

    /// <summary>Gets a value indicating whether the session has been started, after the first startup page frame.</summary>
    internal bool SessionStarted { get; private set; }

    /// <summary>Gets the host timestamp at which an application page first finished loading, or null.</summary>
    internal long? FirstApplicationReady { get; private set; }

    /// <summary>Gets a value indicating whether the browser currently shows a loaded application page.</summary>
    internal bool ShowingApplication => _onApplication && ServiceLookup.Get<IPlatformBrowser>().IsReady;

    /// <summary>Follows the session once; throws when the bundled startup page cannot be shown.</summary>
    /// <param name="hasFrame">Whether the desktop has presented a browser frame.</param>
    /// <param name="session">The run's application session.</param>
    /// <param name="startup">The start's timeline, which records ready and each fallback to the startup page.</param>
    internal void Tick(bool hasFrame, IApplicationSession session, IStartupTimeline startup)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(startup);
        long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        if (!SessionStarted)
        {
            WaitForStartupPage(hasFrame, now, session);
            return;
        }

        if (_onApplication)
        {
            FollowApplicationPage(now, session, startup);
        }
        else
        {
            RetryStartupPage(now, session);
        }

        if (_lastPoll != long.MinValue && ServiceLookup.Get<TimeProvider>().GetElapsedTime(_lastPoll, now) < Poll)
        {
            return;
        }

        _lastPoll = now;
        ApplicationPageState state = session.State;
        if (state.Address is null)
        {
            if (state.Error is not null)
            {
                startup.FellBack();
            }

            ShowStartupPage(state.Error ?? StartingStatus, now, session);
        }
        else if (state.Revision != _applicationRevision || (!_onApplication && _retryAt >= 0 && now >= _retryAt))
        {
            ShowApplicationPage(state, now);
        }
    }

    private static Uri StatusPage(string status, IApplicationSession session) => new(session.StartupPage.AbsoluteUri + "#" + Uri.EscapeDataString(status));

    private void WaitForStartupPage(bool hasFrame, long now, IApplicationSession session)
    {
        if (ServiceLookup.Get<IPlatformBrowser>().IsReady && hasFrame)
        {
            SessionStarted = true;
            session.Start();
            return;
        }

        if (ServiceLookup.Get<TimeProvider>().GetElapsedTime(_created, now) >= LoadDeadline)
        {
            string reason = ServiceLookup.Get<IPlatformBrowser>().LastLoadError ?? "no loaded frame arrived";
            throw new IOException("The bundled startup page could not be shown within fifteen seconds: " + reason);
        }

        RetryStartupPage(now, session);
    }

    private void RetryStartupPage(long now, IApplicationSession session)
    {
        if (ServiceLookup.Get<IPlatformBrowser>().LastLoadError is null)
        {
            _startupFailing = -1;
            return;
        }

        if (_startupFailing < 0)
        {
            _startupFailing = now;
        }
        else if (ServiceLookup.Get<TimeProvider>().GetElapsedTime(_startupFailing, now) >= LoadDeadline)
        {
            throw new IOException("The bundled startup page could not load: " + ServiceLookup.Get<IPlatformBrowser>().LastLoadError);
        }

        if (ServiceLookup.Get<TimeProvider>().GetElapsedTime(_navigated, now) >= FirstPageRetry)
        {
            Navigate(StatusPage(_status, session), now);
        }
    }

    private void FollowApplicationPage(long now, IApplicationSession session, IStartupTimeline startup)
    {
        if (ServiceLookup.Get<IPlatformBrowser>().IsReady)
        {
            _awaitingLoad = false;
            _pageRetry = FirstPageRetry;

            // A loaded page is progress only: the start ends at the one transition to Online (StartupOwner), never here.
            FirstApplicationReady ??= now;
            return;
        }

        // The load deadline applies to DENICE's own navigation; a later navigation the page starts itself has none.
        string? failure = ServiceLookup.Get<IPlatformBrowser>().LastLoadError;
        if (failure is null && _awaitingLoad && ServiceLookup.Get<TimeProvider>().GetElapsedTime(_navigated, now) >= LoadDeadline)
        {
            failure = "The application page did not load within fifteen seconds.";
        }

        if (failure is not null)
        {
            // The application page failed (its load, or its renderer): webengine.page is Down. Back to the startup page; the
            // same ready revision is retried after the back-off.
            ServiceLookup.Get<ApplicationPageWatch>().Down(failure);
            startup.FellBack();
            ShowStartupPage(failure, now, session);
            _retryAt = now + (long)(_pageRetry.TotalSeconds * ServiceLookup.Get<TimeProvider>().TimestampFrequency);
            _pageRetry = TimeSpan.FromTicks(Math.Min(_pageRetry.Ticks * 2, LongestPageRetry.Ticks));
        }
    }

    private void ShowApplicationPage(ApplicationPageState state, long now)
    {
        if (state.Revision != _applicationRevision)
        {
            _pageRetry = FirstPageRetry;
        }

        _applicationRevision = state.Revision;
        _retryAt = -1;
        _onApplication = true;
        Navigate(ApplicationPageRevision.Of(state.Address!, state.Revision), now);
    }

    private void ShowStartupPage(string status, long now, IApplicationSession session)
    {
        if (!_onApplication && string.Equals(status, _status, StringComparison.Ordinal))
        {
            return;
        }

        _onApplication = false;
        _status = status;
        Navigate(StatusPage(status, session), now);
    }

    private void Navigate(Uri url, long now)
    {
        _navigated = now;
        _awaitingLoad = true;
        ServiceLookup.Get<IPlatformBrowser>().Navigate(url);
    }
}
