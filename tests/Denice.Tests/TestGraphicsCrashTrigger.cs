// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test crash of the web engine's graphics: it counts each request in its <see cref="ScriptRunLog"/>, then does what the test
/// chose (report the part Down to the status door, or nothing).
/// </summary>
public sealed class TestGraphicsCrashTrigger : IGraphicsCrashTrigger
{
    private readonly ScriptRunLog _log;
    private readonly Action _crash;

    private TestGraphicsCrashTrigger(ScriptRunLog log, Action crash)
    {
        _log = log;
        _crash = crash;
    }

    /// <inheritdoc />
    public void Request()
    {
        _log.Crashes++;
        _crash();
    }

    /// <summary>Creates a trigger that does what the test chose for each request.</summary>
    /// <param name="log">Where it counts the requests.</param>
    /// <param name="crash">What a request does.</param>
    /// <returns>The trigger.</returns>
    internal static IGraphicsCrashTrigger Create(ScriptRunLog log, Action crash) => new TestGraphicsCrashTrigger(log, crash);
}
