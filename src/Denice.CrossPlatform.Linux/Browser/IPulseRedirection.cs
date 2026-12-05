// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Chromium's redirected libpulse playback (<see cref="PulseRedirection"/>), one per process.</summary>
internal interface IPulseRedirection : IPulseRedirectionTarget, ISymbolLookupTarget
{
    /// <summary>Gets the redirected playback streams open now.</summary>
    int OpenStreams { get; }

    /// <summary>Installs the target with the PulseAudio owner and redirects libcef.so's dlsym lookups through it.</summary>
    /// <param name="cef">libcef.so's jump slots.</param>
    void Install(ElfJumpSlots cef);
}
