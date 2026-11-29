// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>How a PulseAudio-compatible server has answered DENICE's connection so far.</summary>
internal enum ServerAnswer
{
    /// <summary>The context is still connecting.</summary>
    Pending,

    /// <summary>The context is ready: a server answered.</summary>
    Ready,

    /// <summary>The connection failed or was terminated: no server answered.</summary>
    Refused,
}
