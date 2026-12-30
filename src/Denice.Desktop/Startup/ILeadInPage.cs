// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;

namespace Denice.Desktop.Startup;

/// <summary>
/// The application page as the start's owner asks it for the warm-up's lead (<see cref="StartupOwner"/>): prepared once per
/// attempt, then started once, under the attempt's own execution, and released with it. Main thread.
/// </summary>
internal interface ILeadInPage
{
    /// <summary>
    /// Has the page prepare the lead: everything costly (the samples decoded, a running context, its output stream open), so
    /// that starting it later costs nothing more. The outcome is reported from any thread.
    /// </summary>
    /// <param name="execution">The attempt's execution.</param>
    /// <param name="prepared">Told once the page has prepared it.</param>
    /// <param name="failed">Told why, if the page did not prepare it.</param>
    /// <param name="stop">The attempt's stop.</param>
    void Prepare(Guid execution, Action prepared, Action<string> failed, CancellationToken stop);

    /// <summary>Has the page start the prepared lead once, at once; a failure is reported from any thread.</summary>
    /// <param name="execution">The attempt's execution.</param>
    /// <param name="failed">Told why, if the page did not start it.</param>
    /// <param name="stop">The attempt's stop.</param>
    void Start(Guid execution, Action<string> failed, CancellationToken stop);

    /// <summary>Releases the attempt's execution in the page for good: its lead stops, and it never plays again.</summary>
    /// <param name="execution">The attempt's execution.</param>
    void Release(Guid execution);
}
