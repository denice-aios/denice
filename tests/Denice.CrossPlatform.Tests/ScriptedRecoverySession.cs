// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>A session whose state comes from a <see cref="RecoveryScript"/>.</summary>
public sealed class ScriptedRecoverySession : IApplicationSession
{
    private readonly RecoveryScript script;

    private ScriptedRecoverySession(RecoveryScript script)
    {
        this.script = script;
    }

    public Uri StartupPage => RecoveryScript.StartupAddress;

    public ApplicationPageState State => script.State;

    public Task Stopped => Task.CompletedTask;

    /// <summary>Creates the session.</summary>
    /// <param name="script">The script its state comes from.</param>
    /// <returns>The session.</returns>
    public static IApplicationSession Create(RecoveryScript script) => new ScriptedRecoverySession(script ?? throw new ArgumentNullException(nameof(script)));

    public void Start() => script.Starts++;

    public void RequestStop()
    {
        // Nothing to stop.
    }

    public IDisposable Attach(IApplicationEndpoint endpoint) => Denice.TestHelpers.FixedApplicationSession.Unserved(endpoint);
}
