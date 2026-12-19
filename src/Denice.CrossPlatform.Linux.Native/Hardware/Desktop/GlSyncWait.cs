// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>What glClientWaitSync reported for a GL fence (<see cref="IEglGraphics.ClientWaitSync"/>).</summary>
public enum GlSyncWait
{
    /// <summary>No wait has been reported.</summary>
    None = 0,

    /// <summary>GL_ALREADY_SIGNALED: the fence had passed when the call began.</summary>
    AlreadySignaled = 1,

    /// <summary>GL_TIMEOUT_EXPIRED: the fence had not passed when the timeout ran out (at once for a zero timeout).</summary>
    TimeoutExpired = 2,

    /// <summary>GL_CONDITION_SATISFIED: the fence passed during the wait.</summary>
    ConditionSatisfied = 3,

    /// <summary>GL_WAIT_FAILED, or any other value: the wait failed; glGetError says why.</summary>
    WaitFailed = 4,
}
