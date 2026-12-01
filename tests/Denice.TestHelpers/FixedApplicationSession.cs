// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// An application session whose server is a fixed page that becomes ready as soon as the session starts. It has no
/// application server, so an attached endpoint is never served (<see cref="Unserved"/>).
/// </summary>
public sealed class FixedApplicationSession : IApplicationSession
{
    private readonly Uri page;
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ApplicationPageState state = new(0, null, null);
    private int started;

    private FixedApplicationSession(Uri page)
    {
        this.page = page;
    }

    /// <inheritdoc />
    public Uri StartupPage { get; } = new("data:text/html,%3C!doctype%20html%3E%3Ctitle%3EDENICE%3C%2Ftitle%3E");

    /// <inheritdoc />
    public ApplicationPageState State => Volatile.Read(ref state);

    /// <inheritdoc />
    public Task Stopped => stopped.Task;

    /// <summary>Creates a session whose application page is the given address.</summary>
    /// <param name="page">The application page.</param>
    /// <returns>The session.</returns>
    public static IApplicationSession Create(Uri page) => new FixedApplicationSession(page ?? throw new ArgumentNullException(nameof(page)));

    /// <summary>Attaches an endpoint to a scripted session that has no application server: it is never served.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <returns>A handle whose disposal has nothing to detach.</returns>
    public static IDisposable Unserved(IApplicationEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new UnservedEndpoint();
    }

    /// <inheritdoc />
    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) == 0 && !stopped.Task.IsCompleted)
        {
            Volatile.Write(ref state, new ApplicationPageState(1, page, null));
        }
    }

    /// <inheritdoc />
    public void RequestStop() => stopped.TrySetResult();

    /// <inheritdoc />
    public IDisposable Attach(IApplicationEndpoint endpoint) => Unserved(endpoint);

    /// <summary>The handle of an endpoint that no server serves.</summary>
    private sealed class UnservedEndpoint : IDisposable
    {
        public void Dispose()
        {
            // Nothing was attached to a server.
        }
    }
}
