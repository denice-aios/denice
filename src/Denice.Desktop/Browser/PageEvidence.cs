// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.Desktop.Startup;

namespace Denice.Desktop.Browser;

/// <summary>
/// The application page's evidence (<see cref="IStatusEvidence"/>): the revision whose page, on its own screen connection with
/// fresh frames, last answered its input check, as the <see cref="ApplicationPageWatch"/> holds it. Another revision, browser
/// or connection, or the graphics drawing it lost, leaves none until a check answers again. Made only in the assembly's
/// Register method.
/// </summary>
internal sealed class PageEvidence : IStatusEvidence
{
    /// <summary>Initializes a new instance of the <see cref="PageEvidence"/> class. Made only in the assembly's Register method.</summary>
    internal PageEvidence()
    {
    }

    /// <inheritdoc />
    public StatusIdentity? Current =>
        ServiceLookup.Get<ApplicationPageWatch>().Current is { } ready ? new StatusIdentity(ready.PageRevision, 0, ready.ReadyAt) : null;

    /// <inheritdoc />
    public string Describe(StatusIdentity identity) => string.Create(CultureInfo.InvariantCulture, $"page revision {identity.Instance}");

    /// <inheritdoc />
    public void WantFresh(long after) => ServiceLookup.Get<ApplicationPageWatch>().WantFresh(after);
}
