// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Scripting.Run;

namespace Denice.Tests;

/// <summary>What a script run's test screen and recording saw, and every snapshot the run reported.</summary>
public sealed class ScriptRunLog
{
    /// <summary>Gets the cards the screen was asked to show, in order.</summary>
    internal List<DiagnosticsCard> Shown { get; } = [];

    /// <summary>Gets each time the screen was asked to open or close Diagnostics, in order: <c>open</c> or <c>close</c>.</summary>
    internal List<string> Doors { get; } = [];

    /// <summary>Gets the messages the screen was asked to show on message cards, in order.</summary>
    internal List<string> Messages { get; } = [];

    /// <summary>Gets or sets how many crashes of Chromium's graphics were asked for.</summary>
    internal int Crashes { get; set; }

    /// <summary>Gets the run's latest snapshot each time the screen was asked whether it had drawn it, in order.</summary>
    internal List<RunSnapshot> Drawn { get; } = [];

    /// <summary>Gets every snapshot the run reported, in order.</summary>
    internal List<RunSnapshot> Snapshots { get; } = [];

    /// <summary>Gets or sets how many times the recording was told to stop.</summary>
    internal int Stops { get; set; }

    /// <summary>Gets or sets the run as it was when the recording was told to stop.</summary>
    internal RunSnapshot? AtStop { get; set; }

    /// <summary>Records a snapshot.</summary>
    /// <param name="snapshot">The snapshot.</param>
    internal void Changed(RunSnapshot snapshot) => Snapshots.Add(snapshot);
}
