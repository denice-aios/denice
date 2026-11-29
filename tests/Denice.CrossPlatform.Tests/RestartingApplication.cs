// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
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
internal sealed class RestartingApplication
{
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly List<Attachment> _attached = [];
    private IApplicationSession _current;
    private long _revisions;

    private RestartingApplication(TimeProvider clock)
    {
        _clock = clock;
        _current = ApplicationSupervisor.Create(clock, null);
        Session = Restartable.For(this);
    }

    /// <summary>Gets the session the desktop run is given.</summary>
    internal IApplicationSession Session { get; }

    /// <summary>Creates the application; its session starts with <see cref="IApplicationSession.Start"/>.</summary>
    /// <param name="clock">The real clock.</param>
    /// <returns>The application.</returns>
    internal static RestartingApplication Create(TimeProvider clock) => new(clock);

    /// <summary>
    /// Stops the running server and starts its replacement: the old supervisor's stop closes the endpoints' connections,
    /// and the new one serves the same endpoints once it is ready, at a new address.
    /// </summary>
    /// <returns>A task that completes once the old server has been released.</returns>
    internal Task Restart()
    {
        IApplicationSession previous;
        IApplicationSession next = ApplicationSupervisor.Create(_clock, null);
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

    private IApplicationSession Current()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    /// <summary>The session over whichever supervisor runs now.</summary>
    private sealed class Restartable : IApplicationSession
    {
        private readonly RestartingApplication _owner;

        private Restartable(RestartingApplication owner) => _owner = owner;

        public Uri StartupPage => _owner.Current().StartupPage;

        public ApplicationPageState State
        {
            get
            {
                lock (_owner._gate)
                {
                    ApplicationPageState state = _owner._current.State;
                    return state with { Revision = _owner._revisions + state.Revision };
                }
            }
        }

        public Task Stopped => _owner.Current().Stopped;

        public void Start() => _owner.Current().Start();

        public void RequestStop() => _owner.Current().RequestStop();

        public IDisposable Attach(IApplicationEndpoint endpoint)
        {
            lock (_owner._gate)
            {
                var attachment = new Attachment(_owner, endpoint, _owner._current.Attach(endpoint));
                _owner._attached.Add(attachment);
                return attachment;
            }
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Contract fakes are handed back through their interface (DN0004).")]
        internal static IApplicationSession For(RestartingApplication owner) => new Restartable(owner);
    }

    /// <summary>One attached endpoint, re-attached to each new supervisor until it is disposed.</summary>
    private sealed class Attachment(RestartingApplication owner, IApplicationEndpoint endpoint, IDisposable handle) : IDisposable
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
