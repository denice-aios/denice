// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>One registration of a redirected source in the mixer (<see cref="IMixer.Register"/>).</summary>
public interface IMixerClaim
{
    /// <summary>Gets a value indicating whether the render thread is inside the source's mix call.</summary>
    bool InCallback { get; }
}
