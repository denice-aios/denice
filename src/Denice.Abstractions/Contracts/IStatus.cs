// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The one door through which Denice's parts report whether they are up or down, and through which everything else reads
/// it (status engineering design, S1 and S2). Parts are named from a closed list of dotted names (<see cref="Parts"/>); a
/// name not on it is refused. The door writes one run-output line for each change,
/// <c>status part=&lt;name&gt; state=&lt;up|down&gt; reason="&lt;why&gt;" ms=&lt;elapsed&gt;</c>, and ignores a report of
/// the state a part is already in. Reports arrive from the web engine's and the OS's threads; reads take a lock-free snapshot,
/// so the render loop can read every frame, and a wait for any part to be Down (<see cref="WhenAnyDownAsync"/>) misses no
/// brief failure. One owner, registered once.
/// </summary>
public interface IStatus
{
    /// <summary>The web engine's graphics (GPU) process, which runs as its own process.</summary>
    const string WebEngineGraphics = "webengine.graphics";

    /// <summary>The embedded Kestrel web server's current host and the application it serves.</summary>
    const string WebServerApplication = "webserver.application";

    /// <summary>The web engine's current application page: its renderer, its load and its screen connection.</summary>
    const string WebEnginePage = "webengine.page";

    /// <summary>The web engine's Web Audio: the page's audio streams the browser plays into Denice's mixer.</summary>
    const string WebEngineAudio = "webengine.audio";

    /// <summary>Denice Audio: Denice's own mixer and its output to the audio device.</summary>
    const string DeniceAudio = "denice.audio";

    /// <summary>Gets the closed list of part names: only these may report or be read.</summary>
    static IReadOnlyList<string> Parts { get; } = [WebEngineGraphics, WebServerApplication, WebEnginePage, WebEngineAudio, DeniceAudio];

    /// <summary>Gets a value indicating whether any part is Down now.</summary>
    bool AnyDown { get; }

    /// <summary>
    /// A part's state as its one word, <c>up</c> or <c>down</c>: the word the status line writes and the word a script
    /// compares the part's fact with.
    /// </summary>
    /// <param name="state">The state.</param>
    /// <returns>The word.</returns>
    static string Word(PartState state) => state == PartState.Up ? "up" : "down";

    /// <summary>A part reports its state; the same state twice is ignored.</summary>
    /// <param name="part">The part's name, one of <see cref="Parts"/>.</param>
    /// <param name="state">The state it is in now.</param>
    /// <param name="reason">Why, as the log line gives it.</param>
    /// <exception cref="System.ArgumentException">The name is not one of <see cref="Parts"/>, or the reason is empty.</exception>
    void Report(string part, PartState state, string reason);

    /// <summary>Reads a part's latest state.</summary>
    /// <param name="part">The part's name, one of <see cref="Parts"/>.</param>
    /// <returns>The latest state, or Unknown with the reason before the part's first report.</returns>
    /// <exception cref="System.ArgumentException">The name is not one of <see cref="Parts"/>.</exception>
    MachineFact<PartState> Read(string part);

    /// <summary>
    /// Waits until any part is Down: at once when one already is, and otherwise at the next Down report, even when an Up
    /// report follows before the wait's continuation runs. Cancelling the wait removes it.
    /// </summary>
    /// <param name="stopping">Ends and removes the wait.</param>
    /// <returns>A task that completes when a part is Down, or is cancelled with <paramref name="stopping"/>.</returns>
    Task WhenAnyDownAsync(CancellationToken stopping);
}
