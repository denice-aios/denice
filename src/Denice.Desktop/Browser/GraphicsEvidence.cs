// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.Desktop.Startup;

namespace Denice.Desktop.Browser;

/// <summary>
/// The web engine's graphics evidence (<see cref="IStatusEvidence"/>): the graphics process the page's frames were last seen
/// drawing from, with frames flowing for <see cref="GraphicsStatusWatch.Flowing"/>, as the graphics watch reported it to the
/// <see cref="GraphicsProcessReporter"/>. A process lost or replaced leaves none until the new one has drawn. Made only in the
/// assembly's Register method.
/// </summary>
internal sealed class GraphicsEvidence : IStatusEvidence
{
    /// <summary>Initializes a new instance of the <see cref="GraphicsEvidence"/> class. Made only in the assembly's Register method.</summary>
    internal GraphicsEvidence()
    {
    }

    /// <inheritdoc />
    public StatusIdentity? Current =>
        ServiceLookup.Get<GraphicsProcessReporter>().Drawing is { } drawing ? new StatusIdentity(drawing.Target.Process, drawing.Target.Losses, drawing.At) : null;

    /// <inheritdoc />
    public string Describe(StatusIdentity identity) =>
        string.Create(CultureInfo.InvariantCulture, $"gpu process {identity.Instance} after {identity.Generation} loss(es)");

    /// <inheritdoc />
    public void WantFresh(long after) => ServiceLookup.Get<GraphicsProcessReporter>().WantFresh(after);
}
