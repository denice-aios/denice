// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>
/// One step's evidence for one attempt of the start, made only by the <see cref="StartupCoordinator"/>. A report counts only
/// while its attempt is current, its handle has not reported a loss and the start is not yet online; any other report,
/// such as a delayed callback from an earlier instance, is ignored.
/// </summary>
internal interface IStartupEvidence
{
    /// <summary>Reports the step's result as currently proven.</summary>
    void ReportReady();

    /// <summary>
    /// Reports the step's result as lost: the transition is withheld, and this handle never counts again; the step is
    /// proven again only through a later attempt's handle.
    /// </summary>
    /// <param name="reason">Why, in words, as the start's waiting text names it.</param>
    void ReportLost(string reason);
}
