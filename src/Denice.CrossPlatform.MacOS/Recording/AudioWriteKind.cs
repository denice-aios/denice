// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Recording;

/// <summary>What an audio track writes next.</summary>
internal enum AudioWriteKind
{
    /// <summary>Nothing to write now: the track is complete up to its target, or this drain's silence budget is spent.</summary>
    None,

    /// <summary>A block of silence.</summary>
    Silence,

    /// <summary>The queued packet.</summary>
    Packet,
}
