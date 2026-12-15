// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Shared-mode, event-driven output streams on the system's default console render endpoint, opened through DENICE's own
/// <c>CoCreateInstance</c> (never libcef.dll's redirected slot), at a float stereo format the audio engine converts from
/// (<c>AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM</c> with <c>SRC_DEFAULT_QUALITY</c>). A stream is an <see cref="IRenderOutput"/>
/// its opener disposes.
/// Every member runs on one thread that has joined the multithreaded apartment (<see cref="IComApartment"/>).
/// </summary>
public interface IRenderEndpoint
{
    /// <summary>
    /// Watches the default console render endpoint. <paramref name="changed"/> runs on an MMDevice notification thread
    /// each time it changes; it must return quickly and must not throw.
    /// </summary>
    /// <param name="changed">What to run on a change.</param>
    /// <param name="watch">The watch, when started; disposing it stops the notifications and releases the enumerator.</param>
    /// <param name="failure">The failure, when DENICE's enumerator could not be created.</param>
    /// <returns>Whether the watch started.</returns>
    bool TryWatchDefault(Action changed, [NotNullWhen(true)] out IDisposable? watch, out ComFailure failure);

    /// <summary>
    /// Opens a stream on the current default endpoint, prefills its whole buffer with silence and starts it. The stream
    /// signals <paramref name="wake"/> once per device period and holds a reference to its handle until it is disposed.
    /// </summary>
    /// <param name="sampleRate">The stream's rate in Hz.</param>
    /// <param name="wake">The event the stream signals.</param>
    /// <param name="stream">The started stream, when opened.</param>
    /// <param name="failure">The step that failed, when not opened; nothing is left open.</param>
    /// <returns>Whether the stream was opened.</returns>
    bool TryOpen(int sampleRate, EventWaitHandle wake, [NotNullWhen(true)] out IRenderOutput? stream, out ComFailure failure);
}
