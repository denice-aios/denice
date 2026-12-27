// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop;

/// <summary>
/// Keeps what the desktop still retains undisposed when production ends: after a run whose browser did not close,
/// Chromium's callbacks may still reach the window, the frames thread and the browser mixer with its output, so they are
/// left to the process's exit (<see cref="IPlatformDesktop.Retains"/>). Added in the assembly's Register method.
/// </summary>
internal sealed class DesktopShutdownHold : IShutdownHold
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DesktopShutdownHold"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal DesktopShutdownHold()
    {
    }

    /// <inheritdoc />
    public string? Keeps(object service) => ServiceLookup.Get<IPlatformDesktop>().Retains(service);
}
