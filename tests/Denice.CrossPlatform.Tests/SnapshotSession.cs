// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A session whose snapshot the test supplies (<see cref="IApplicationSession.State"/>): it neither starts nor stops anything
/// and attaches no endpoint; only its snapshot is read, as the server's evidence reads it.
/// </summary>
public sealed class SnapshotSession : IApplicationSession
{
    private readonly Func<ApplicationPageState> _state;

    private SnapshotSession(Func<ApplicationPageState> state) => _state = state;

    /// <inheritdoc />
    public Uri StartupPage { get; } = new("data:text/html,status");

    /// <inheritdoc />
    public ApplicationPageState State => _state();

    /// <inheritdoc />
    public Task Stopped => Task.CompletedTask;

    /// <summary>Creates the session.</summary>
    /// <param name="state">Gives the snapshot each time it is read.</param>
    /// <returns>The session.</returns>
    public static IApplicationSession Create(Func<ApplicationPageState> state) => new SnapshotSession(state ?? throw new ArgumentNullException(nameof(state)));

    /// <inheritdoc />
    public void Start()
    {
    }

    /// <inheritdoc />
    public void RequestStop()
    {
    }

    /// <inheritdoc />
    public IDisposable Attach(ApplicationEndpoint endpoint) => throw new InvalidOperationException("Only the snapshot of this session is read.");
}
