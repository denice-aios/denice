// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The crash of Chromium's graphics process a diagnostics script asked for (<see cref="Abstractions.Contracts.IGraphicsCrashTrigger"/>),
/// waiting for the browser's thread. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsCrashRequests : BrowserThreadRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsCrashRequests"/> class, with nothing asked. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal GraphicsCrashRequests()
    {
    }
}
