// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// A test recording: it counts each stop in its <see cref="ScriptRunLog"/> with the run as it was then, and stops at
/// once or fails as the test chose.
/// </summary>
public sealed class TestRunRecorder : IRunRecorder
{
    private readonly ScriptRunLog _log;
    private readonly Exception? _failure;

    private TestRunRecorder(ScriptRunLog log, Exception? failure)
    {
        _log = log;
        _failure = failure;
    }

    /// <summary>Creates a recording.</summary>
    /// <param name="log">Where it records its stops.</param>
    /// <param name="failure">What stopping fails with, or <see langword="null"/> to stop at once.</param>
    /// <returns>The recording.</returns>
    public static IRunRecorder Create(ScriptRunLog log, Exception? failure = null) =>
        new TestRunRecorder(log ?? throw new ArgumentNullException(nameof(log)), failure);

    /// <inheritdoc />
    public Task StopAsync()
    {
        _log.Stops++;
        _log.AtStop = _log.Snapshots[^1];
        return _failure is null ? Task.CompletedTask : Task.FromException(_failure);
    }
}
