// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The macOS <see cref="ILatencyCriticalActivity"/>: an <c>NSProcessInfo</c> activity, latency-critical and user-initiated,
/// through the process-activity owner (<see cref="IProcessActivity"/>), which keeps macOS from napping the process and
/// from coalescing its timers while the run's frames play. Made only in the assembly's Register method.
/// </summary>
internal sealed class MacLatencyCriticalActivity : ILatencyCriticalActivity
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MacLatencyCriticalActivity"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacLatencyCriticalActivity()
    {
    }

    /// <inheritdoc />
    public string Begin() =>
        ServiceLookup.Get<IProcessActivity>().BeginLatencyCritical("Denice plays its frames and asks Chromium for its frames on a 60 Hz clock.")
            ? "NSProcessInfo activity, latency-critical and user-initiated"
            : "none: NSProcessInfo began no activity";

    /// <inheritdoc />
    public void Finish() => ServiceLookup.Get<IProcessActivity>().Finish();
}
