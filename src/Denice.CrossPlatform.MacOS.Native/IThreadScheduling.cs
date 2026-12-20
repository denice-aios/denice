// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The scheduling of the calling thread, read and set with libSystem's pthread calls: the one owner of
/// <c>pthread_self</c>, <c>pthread_getschedparam</c>, <c>pthread_setschedparam</c> and <c>sched_get_priority_max</c> in the
/// native owner table.
/// </summary>
public interface IThreadScheduling
{
    /// <summary>
    /// Sets the calling thread's priority to the top of its scheduling policy's range (<c>sched_get_priority_max</c>), keeping
    /// the policy.
    /// </summary>
    /// <returns>The priority before and after, or the error that left it unchanged.</returns>
    ThreadPriorityChange SetCallingThreadToTopPriority();
}
