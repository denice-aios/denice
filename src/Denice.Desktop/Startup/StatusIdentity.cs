// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Startup;

/// <summary>
/// What a status part's source observed (<see cref="IStatusEvidence"/>), as numbers, and when: compared without allocating,
/// so the audio thread's commit check can read it; words for it come only from <see cref="IStatusEvidence.Describe"/>.
/// </summary>
/// <param name="Instance">What was observed: the graphics process's id; the page's or the server's revision.</param>
/// <param name="Generation">Its generation where the instance alone does not name it: the graphics losses before the process; 0 otherwise.</param>
/// <param name="At">When it was observed, the clock's timestamp.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct StatusIdentity(long Instance, long Generation, long At)
{
    /// <summary>Whether another observation names the same thing, whenever it was observed.</summary>
    /// <param name="other">The other observation.</param>
    /// <returns>Whether both name the same instance and generation.</returns>
    internal bool Names(StatusIdentity other) => Instance == other.Instance && Generation == other.Generation;
}
