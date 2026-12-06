// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The desktop's <see cref="IGraphicsCrashTrigger"/>: each request waits in the registered
/// <see cref="GraphicsCrashRequests"/> until the browser's thread takes it. Made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsCrashTrigger : IGraphicsCrashTrigger
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsCrashTrigger"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal GraphicsCrashTrigger()
    {
    }

    /// <inheritdoc />
    public void Request(GraphicsCrashMoment moment) => ServiceLookup.Get<GraphicsCrashRequests>().Ask(moment);
}
