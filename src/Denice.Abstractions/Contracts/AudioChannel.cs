// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>The channel a Diagnostics sound plays on; a script writes <c>left</c>, <c>right</c> or <c>both</c>.</summary>
public enum AudioChannel
{
    /// <summary>The left channel only; the right channel is silent.</summary>
    Left,

    /// <summary>The right channel only; the left channel is silent.</summary>
    Right,

    /// <summary>Both channels.</summary>
    Both,
}
