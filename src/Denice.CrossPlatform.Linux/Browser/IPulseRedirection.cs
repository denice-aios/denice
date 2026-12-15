// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Chromium's redirected libpulse playback (<see cref="PulseRedirection"/>), one per process.</summary>
internal interface IPulseRedirection : IPulseRedirectionTarget
{
    /// <summary>Gets the redirected playback streams open now.</summary>
    int OpenStreams { get; }
}
