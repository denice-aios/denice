// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>The session of a <see cref="RestartingApplication"/>: it acts on whichever supervisor runs now.</summary>
public sealed class RestartableSession : IApplicationSession
{
    private readonly RestartingApplication _owner;

    private RestartableSession(RestartingApplication owner) => _owner = owner;

    /// <inheritdoc />
    public Uri StartupPage => _owner.Current().StartupPage;

    /// <inheritdoc />
    public ApplicationPageState State => _owner.State();

    /// <inheritdoc />
    public Task Stopped => _owner.Current().Stopped;

    /// <summary>Creates the session.</summary>
    /// <param name="owner">The application whose supervisors it acts on.</param>
    /// <returns>The session.</returns>
    public static IApplicationSession Create(RestartingApplication owner) => new RestartableSession(owner ?? throw new ArgumentNullException(nameof(owner)));

    /// <inheritdoc />
    public void Start() => _owner.Current().Start();

    /// <inheritdoc />
    public void RequestStop() => _owner.Current().RequestStop();

    /// <inheritdoc />
    public IDisposable Attach(IApplicationEndpoint endpoint) => _owner.Attach(endpoint);
}
