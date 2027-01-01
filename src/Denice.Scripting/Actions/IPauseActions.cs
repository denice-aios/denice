// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;

namespace Denice.Scripting.Actions;

/// <summary>What the <c>pause</c> action does (<see cref="PauseActions"/>).</summary>
internal interface IPauseActions
{
    /// <summary>Holds the script's thread for <paramref name="time"/> on the lookup's clock; stopping the run ends it at once.</summary>
    /// <param name="time">How long, greater than zero.</param>
    /// <param name="stopping">The run's stop token.</param>
    void Pause(TimeSpan time, CancellationToken stopping);
}
