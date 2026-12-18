// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The macOS <see cref="IDisplayThreadPriority"/>: the calling thread's time-sharing priority is set to the top of its
/// policy's range (<c>sched_get_priority_max</c>, 47), the level macOS gives user-interactive work (xnu's
/// <c>BASEPRI_FOREGROUND</c>), where the desktop's main thread and Chromium's display-critical threads run. A .NET thread
/// cannot be given a quality-of-service class: the runtime sets its scheduling at creation, which opts it out, and
/// <c>pthread_set_qos_class_self_np</c> then fails with <c>EPERM</c>; .NET's highest <c>ThreadPriority</c> reaches only 33.
/// The priority stays time-sharing, so the kernel still lowers it while the thread uses the CPU heavily. The owner of
/// libSystem's <c>pthread_self</c>, <c>pthread_getschedparam</c>, <c>pthread_setschedparam</c> and
/// <c>sched_get_priority_max</c>. Made only in the assembly's Register method.
/// </summary>
internal sealed partial class MacDisplayThreadPriority : IDisplayThreadPriority
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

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
        nint self = ThreadSelf();
        int error = GetSchedulingParameters(self, out int policy, out SchedulingParameters parameters);
        if (error != 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"priority unchanged: pthread_getschedparam failed with {error}");
        }

        int top = PriorityMaximum(policy);
        int was = parameters.Priority;
        parameters.Priority = top;
        error = SetSchedulingParameters(self, policy, in parameters);
        return error == 0
            ? string.Create(CultureInfo.InvariantCulture, $"time-sharing priority {top}, was {was}")
            : string.Create(CultureInfo.InvariantCulture, $"priority {was} unchanged: pthread_setschedparam to {top} failed with {error}");
    }

    // The calling thread (pthread_self).
    [LibraryImport(LibSystem, EntryPoint = "pthread_self")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint ThreadSelf();

    // A thread's scheduling policy and parameters (pthread_getschedparam); returns 0 or an errno value.
    [LibraryImport(LibSystem, EntryPoint = "pthread_getschedparam")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetSchedulingParameters(nint thread, out int policy, out SchedulingParameters parameters);

    // Sets a thread's scheduling policy and parameters (pthread_setschedparam); returns 0 or an errno value.
    [LibraryImport(LibSystem, EntryPoint = "pthread_setschedparam")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetSchedulingParameters(nint thread, int policy, in SchedulingParameters parameters);

    // The highest priority of a scheduling policy (sched_get_priority_max).
    [LibraryImport(LibSystem, EntryPoint = "sched_get_priority_max")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int PriorityMaximum(int policy);

    // sys/_pthread/_pthread_types.h: struct sched_param, the priority and four opaque bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct SchedulingParameters
    {
        internal int Priority;
        internal int Opaque;
    }
}
