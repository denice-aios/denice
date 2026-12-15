// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Chromium's redirected ALSA output (<see cref="AlsaRedirection"/>), one per process.</summary>
internal interface IAlsaRedirection : IAlsaRedirectionTarget
{
    /// <summary>Gets the DENICE playback pcms open now.</summary>
    int OpenStreams { get; }
}
