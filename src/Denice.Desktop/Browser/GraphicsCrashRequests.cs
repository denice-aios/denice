// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The crash of Chromium's graphics process a diagnostics script asked for (<see cref="Abstractions.Contracts.IGraphicsCrashTrigger"/>),
/// waiting for the browser's thread: <see cref="CefPlatformBrowser"/> takes it in its pump. Thread-safe. One per process,
/// made only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsCrashRequests
{
    private int _asked;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsCrashRequests"/> class, with nothing asked. Made only in the
    /// assembly's Register method.
    /// </summary>
    internal GraphicsCrashRequests()
    {
    }

    /// <summary>Asks for the crash; it waits until the browser takes it.</summary>
    internal void Ask() => Volatile.Write(ref _asked, 1);

    /// <summary>Takes the crash's request.</summary>
    /// <returns>Whether it was asked; it is then no longer waiting.</returns>
    internal bool Take() => Interlocked.Exchange(ref _asked, 0) == 1;
}
