// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Crashes Denice's graphics on request, so a diagnostics run can record what happens (Tim: "We can then trigger that
/// some how when we want to see what happens with the video."). Nothing crashes unless it is asked. Thread-safe: the
/// browser's thread carries the request out.
/// </summary>
public interface IGraphicsCrashTrigger
{
    /// <summary>Asks for a graphics crash; nonblocking.</summary>
    /// <param name="moment">When the crash happens.</param>
    void Request(GraphicsCrashMoment moment);
}
