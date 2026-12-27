// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IThreadScheduling"/> adapter: the single owner of libSystem's <c>pthread_self</c>,
/// <c>pthread_getschedparam</c>, <c>pthread_setschedparam</c> and <c>sched_get_priority_max</c> in the native owner table.
/// Its <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c>, made only in its assembly's
/// <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed partial class ThreadScheduling : IThreadScheduling
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    /// <summary>
    /// Initializes a new instance of the <see cref="ThreadScheduling"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal ThreadScheduling()
    {
    }

    /// <inheritdoc />
    public ThreadPriorityChange SetCallingThreadToTopPriority()
    {
        nint self = ThreadSelf();
        int error = GetSchedulingParameters(self, out int policy, out SchedulingParameters parameters);
        if (error != 0)
        {
            return new ThreadPriorityChange("pthread_getschedparam", error, 0, 0);
        }

        int was = parameters.Priority;
        parameters.Priority = PriorityMaximum(policy);
        error = SetSchedulingParameters(self, policy, in parameters);
        return error == 0
            ? new ThreadPriorityChange(null, 0, was, parameters.Priority)
            : new ThreadPriorityChange("pthread_setschedparam", error, was, was);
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
