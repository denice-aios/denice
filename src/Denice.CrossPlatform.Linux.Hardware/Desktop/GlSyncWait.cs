// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Hardware.Desktop;

/// <summary>What glClientWaitSync reported for a GL fence (<see cref="IEglGraphics.ClientWaitSync"/>).</summary>
internal enum GlSyncWait : uint
{
    /// <summary>GL_ALREADY_SIGNALED: the fence had passed when the call began.</summary>
    AlreadySignaled = 0x911A,

    /// <summary>GL_TIMEOUT_EXPIRED: the fence had not passed when the timeout ran out (at once for a zero timeout).</summary>
    TimeoutExpired = 0x911B,

    /// <summary>GL_CONDITION_SATISFIED: the fence passed during the wait.</summary>
    ConditionSatisfied = 0x911C,

    /// <summary>GL_WAIT_FAILED: the wait failed; glGetError says why.</summary>
    WaitFailed = 0x911D,
}
