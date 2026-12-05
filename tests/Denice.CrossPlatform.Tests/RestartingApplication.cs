// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A real application session (<see cref="Session"/>) whose server the Linux page speech proof can restart from outside.
/// It runs a real <see cref="ApplicationSupervisor"/>; <see cref="Restart"/> stops that supervisor, which tears down its
/// current attempt and so closes every connection of the attached endpoints, and starts a new real supervisor, on a new
/// port, serving the same attached endpoints. The session's state continues the revisions, so a restart reads as the
/// supervisor's own recovery does: unavailable, then ready at a new address. (The supervisor offers no public way to stop
/// only its current attempt; its own recovery serving the same endpoints on the new port is proven in Denice.Tests.)
/// </summary>
public sealed class RestartingApplication
{
    private readonly Lock _gate = new();
    private readonly List<Attachment> _attached = [];
    private IApplicationSession _current;
    private long _revisions;

    private RestartingApplication()
    {
        _current = NewSupervisor();
        Session = RestartableSession.Create(this);
    }

    /// <summary>Gets the session the desktop run is given.</summary>
    internal IApplicationSession Session { get; }

    /// <summary>
    /// Creates the application over the registered application server; its session starts with
    /// <see cref="IApplicationSession.Start"/>.
    /// </summary>
    /// <returns>The application.</returns>
    internal static RestartingApplication Create() => new();

    /// <summary>
    /// Stops the running server and starts its replacement: the old supervisor's stop closes the endpoints' connections,
    /// and the new one serves the same endpoints once it is ready, at a new address.
    /// </summary>
    /// <returns>A task that completes once the old server has been released.</returns>
    internal Task Restart()
    {
        IApplicationSession previous;
        IApplicationSession next = NewSupervisor();
        lock (_gate)
        {
            previous = _current;
            _revisions += previous.State.Revision + 1;
            _current = next;
        }

        previous.RequestStop();
        lock (_gate)
        {
            foreach (Attachment attachment in _attached)
            {
                attachment.Move(next);
            }
        }

        next.Start();
        return previous.Stopped;
    }

    /// <summary>Gets the supervisor that runs now.</summary>
    /// <returns>The current supervisor's session.</returns>
    internal IApplicationSession Current()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    /// <summary>Gets the current supervisor's state, its revision continued past every replaced supervisor's.</summary>
    /// <returns>The state.</returns>
    internal ApplicationPageState State()
    {
        lock (_gate)
        {
            ApplicationPageState state = _current.State;
            return state with { Revision = _revisions + state.Revision };
        }
    }

    /// <summary>Attaches an endpoint to the current supervisor and to each one that replaces it, until it is disposed.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>The attachment.</returns>
    internal IDisposable Attach(ApplicationEndpoint endpoint)
    {
        lock (_gate)
        {
            var attachment = new Attachment(this, endpoint, _current.Attach(endpoint));
            _attached.Add(attachment);
            return attachment;
        }
    }

    /// <summary>Makes a new real supervisor with the registered session maker, as the app does.</summary>
    private static IApplicationSession NewSupervisor() => ServiceLookup.Get<ApplicationSessionMaker>()(null, null);

    /// <summary>One attached endpoint, re-attached to each new supervisor until it is disposed.</summary>
    private sealed class Attachment(RestartingApplication owner, ApplicationEndpoint endpoint, IDisposable handle) : IDisposable
    {
        private IDisposable? _handle = handle;

        public void Dispose()
        {
            lock (owner._gate)
            {
                _ = owner._attached.Remove(this);
                _handle?.Dispose();
                _handle = null;
            }
        }

        internal void Move(IApplicationSession next)
        {
            _handle?.Dispose();
            _handle = next.Attach(endpoint);
        }
    }
}
