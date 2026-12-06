// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>The desktop's startup X11 error scope (<see cref="X11StartupErrors"/>), one per process.</summary>
internal interface IX11StartupErrors : IX11ErrorTarget
{
    /// <summary>Opens the scope before other Xlib clients start: protocol errors on the display are captured.</summary>
    /// <param name="display">The startup connection.</param>
    /// <param name="failures">The run's graphics recorder, which the error handler reports its own failures through.</param>
    void Begin(nint display, CallbackFailures failures);

    /// <summary>Drains asynchronous protocol errors while the startup callback is installed.</summary>
    void Complete();

    /// <summary>Restores the prior handler and closes the scope; does nothing when no scope is open.</summary>
    void End();
}
