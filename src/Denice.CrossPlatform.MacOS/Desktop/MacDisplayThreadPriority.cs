// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The macOS <see cref="IDisplayThreadPriority"/>: the calling thread's time-sharing priority is set to the top of its
/// policy's range (47) through the pthread owner (<see cref="IThreadScheduling"/>), the level macOS gives user-interactive
/// work (xnu's <c>BASEPRI_FOREGROUND</c>), where the desktop's main thread and Chromium's display-critical threads run. A
/// .NET thread cannot be given a quality-of-service class: the runtime sets its scheduling at creation, which opts it out,
/// and <c>pthread_set_qos_class_self_np</c> then fails with <c>EPERM</c>; .NET's highest <c>ThreadPriority</c> reaches
/// only 33. The priority stays time-sharing, so the kernel still lowers it while the thread uses the CPU heavily. Made only
/// in the assembly's Register method.
/// </summary>
internal sealed class MacDisplayThreadPriority : IDisplayThreadPriority
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MacDisplayThreadPriority"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacDisplayThreadPriority()
    {
    }

    /// <inheritdoc />
    public string SetCallingThreadToDisplayLevel()
    {
        ThreadPriorityChange change = ServiceLookup.Get<IThreadScheduling>().SetCallingThreadToTopPriority();
        return change.Failed is { } call
            ? string.Create(CultureInfo.InvariantCulture, $"priority {change.Was} unchanged: {call} failed with {change.Error}")
            : string.Create(CultureInfo.InvariantCulture, $"time-sharing priority {change.Now}, was {change.Was}");
    }
}
