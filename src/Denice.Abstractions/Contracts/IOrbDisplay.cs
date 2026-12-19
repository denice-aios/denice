// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The orb's display stack (Tim, Dec 15: "Think of it all as things the Orb can do: Orb capabilities consumed by the system,
/// controllable by diagnostics scripts"): a caller asks the orb to show something (<see cref="OrbContent"/>) for a time once it
/// is fully formed, at a priority. The highest priority shows first, first come first served within a priority; a higher
/// priority cuts in at the orb's next shared keyframe, so the orb never jumps. The idle orb shows when nothing is asked; the
/// boot show is the first showing, at <see cref="OrbPriority.Boot"/>, which callers are refused. Thread-safe.
/// </summary>
public interface IOrbDisplay
{
    /// <summary>Asks the orb to show something; the showing waits its turn on the stack.</summary>
    /// <param name="request">What to show, for how long once formed, and at what priority.</param>
    /// <param name="cancel">Cancels the showing: a waiting one leaves the stack, a shown one ends at the next shared keyframe.</param>
    /// <returns>A task that completes when the showing has ended, with how it ended.</returns>
    Task<OrbShowingResult> ShowAsync(OrbShowRequest request, CancellationToken cancel);
}
