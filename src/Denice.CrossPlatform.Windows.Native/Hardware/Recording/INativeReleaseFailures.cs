// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// Where <see cref="NativeReleaseKeeper"/> reports what goes wrong while it waits for native code to let go of a callback
/// it keeps: a failed check or disposal, and a callback native code still holds when the keeper shuts down. This assembly
/// defines it and the Windows library implements it over Denice's callback failure recording, as the redirected audio
/// reaches the mixer through <see cref="ICefAudioSink"/>. A keeper's timer calls it on a thread-pool thread.
/// </summary>
public interface INativeReleaseFailures
{
    /// <summary>Records that checking whether native code still holds a kept callback, or disposing it, failed.</summary>
    /// <param name="callback">The callback's description.</param>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded and not caught; otherwise
    /// <see langword="true"/>.</returns>
    bool CheckFailed(string callback, Exception failure);

    /// <summary>
    /// Records that native code still held a kept callback when the keeper shut down; the keeper keeps it and disposes it
    /// once native code lets go.
    /// </summary>
    /// <param name="callback">The callback's description.</param>
    void StillHeldAtShutdown(string callback);
}
