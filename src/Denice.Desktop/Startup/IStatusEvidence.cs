// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>
/// The evidence a status part's Up rests on, as the part's own source wrote it when it observed it: the identity of what
/// was observed (the graphics process and its generation, the application page's revision) and the moment it was observed.
/// A status step binds its proof to it (<see cref="StatusStep"/>): only evidence observed after the attempt began proves the
/// attempt, and evidence its source has since given up (a lost process, another page) loses the step. Thread-safe.
/// </summary>
internal interface IStatusEvidence
{
    /// <summary>
    /// Gets the source's current evidence; null while it has none, such as after a loss or a change of page and before it
    /// observes the part again.
    /// </summary>
    StatusIdentity? Current { get; }

    /// <summary>
    /// Asks the source to observe the part afresh after a moment, without forcing it down: a healthy part is checked again
    /// where it stands, and its evidence then carries a later moment.
    /// </summary>
    /// <param name="after">The moment, the clock's timestamp.</param>
    void WantFresh(long after);

    /// <summary>
    /// Says what an observation of this source names, for the online event and the run's output: never on the audio thread,
    /// and never an address or anything a page wrote.
    /// </summary>
    /// <param name="identity">An observation of this source.</param>
    /// <returns>Its words, such as "gpu process 51429 after 1 loss(es)".</returns>
    string Describe(StatusIdentity identity);
}
