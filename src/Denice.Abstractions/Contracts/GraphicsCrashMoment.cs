// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// When a requested graphics crash happens (<see cref="IGraphicsCrashTrigger"/>). Both exist to watch, with a recording,
/// what a graphics failure does to Denice; neither happens unless a diagnostics script asks for it.
/// </summary>
public enum GraphicsCrashMoment
{
    /// <summary>
    /// Now, mid-run: Chromium's own GPU crash (<c>chrome://gpucrash</c>) on the graphics thread. With graphics in
    /// Denice's process, it ends Denice.
    /// </summary>
    Now,

    /// <summary>
    /// At quit: the browser's last frame is still being copied back from the GPU when CEF shuts down, the break of
    /// issue #189 (exit 139 in <c>gpu::Scheduler::ScheduleTaskHelper</c> during <c>CefShutdown</c>).
    /// </summary>
    AtQuit,
}
