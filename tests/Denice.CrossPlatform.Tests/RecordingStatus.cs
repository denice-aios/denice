// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test status door: it records every report in its <see cref="StatusLog"/> and reads back each part's latest state.
/// Thread-safe.
/// </summary>
internal sealed class RecordingStatus : IStatus
{
    private readonly StatusLog _log;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PartState> _states = new(StringComparer.Ordinal);

    private RecordingStatus(StatusLog log) => _log = log;

    /// <inheritdoc />
    public bool AnyDown
    {
        get
        {
            lock (_gate)
            {
                return _states.ContainsValue(PartState.Down);
            }
        }
    }

    /// <inheritdoc />
    public void Report(string part, PartState state, string reason)
    {
        lock (_gate)
        {
            _states[part] = state;
        }

        _log.Add($"{part} {IStatus.Word(state)} {reason}");
    }

    /// <inheritdoc />
    public MachineFact<PartState> Read(string part)
    {
        lock (_gate)
        {
            return _states.TryGetValue(part, out PartState state)
                ? new MachineFact<PartState>(state)
                : new MachineFact<PartState>(MachineFactState.Unknown, $"{part} has not reported yet.");
        }
    }

    /// <summary>Creates a door that records into <paramref name="log"/>.</summary>
    /// <param name="log">Where the reports go.</param>
    /// <returns>The door.</returns>
    internal static IStatus Create(StatusLog log) => new RecordingStatus(log);
}
