// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Forces a crash of the web engine's graphics (GPU) process on request, so a diagnostics run can record what happens (Tim:
/// "We can then trigger that some how when we want to see what happens with the video."). Nothing crashes unless it is
/// asked. Thread-safe: the browser's thread carries the request out.
/// </summary>
public interface IGraphicsCrashTrigger
{
    /// <summary>Asks for the crash; nonblocking. The browser carries it out on its next pump.</summary>
    void Request();
}
