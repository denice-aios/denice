// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// One redirected WASAPI render client, as the mixer side keeps it (<see cref="ICefAudioSink.OpenRenderClient"/>). This
/// assembly's COM object answers Chromium's <c>IAudioClient</c>, <c>IAudioRenderClient</c> and <c>IAudioClock</c> calls,
/// owns the buffer Chromium writes into, and calls this with what Chromium releases. Chromium's threads call it
/// concurrently.
/// </summary>
public interface IRedirectedRenderClient : IDisposable
{
    /// <summary>Gets whether a format can be mixed as it is (<c>IsFormatSupported</c>, and the check before Initialize).</summary>
    /// <param name="format">The format Chromium offers.</param>
    /// <returns>Whether it is mixable.</returns>
    bool Accepts(WaveFormat format);

    /// <summary>Starts the client once (<c>IAudioClient::Initialize</c>, shared mode); it is not mixed until it is started.</summary>
    /// <param name="format">The accepted format.</param>
    /// <param name="bufferDuration">The buffer Chromium asked for, in 100 ns units.</param>
    /// <returns>The buffer size in frames the client reports.</returns>
    int Initialize(WaveFormat format, long bufferDuration);

    /// <summary>Gets the frames written but not yet mixed (<c>GetCurrentPadding</c>), at most the buffer size.</summary>
    /// <returns>The frames.</returns>
    int Padding();

    /// <summary>
    /// Starts or stops mixing the client (<c>Start</c>, <c>Stop</c>): starting joins the mixer, stopping leaves it once any
    /// mix in progress is done, so the client's event is not signalled after Stop returns. Chromium may stop and start the
    /// same client many times.
    /// </summary>
    /// <param name="playing">Whether to mix it.</param>
    void SetPlaying(bool playing);

    /// <summary>Flushes the client and restarts its position at zero (<c>Reset</c>).</summary>
    void Reset();

    /// <summary>
    /// Gives the client Chromium's period event (<c>SetEventHandle</c>), signalled once per mixed cycle. The client calls
    /// <paramref name="open"/> once and owns the event it returns: it disposes the event it replaces once the new one is
    /// in place, and the event it holds when it is disposed. Disposing the event never closes Chromium's handle.
    /// <see langword="null"/> removes the event.
    /// </summary>
    /// <param name="open">Makes an event that signals Chromium's handle.</param>
    void UseEvent(Func<EventWaitHandle>? open);

    /// <summary>Takes one buffer Chromium released (<c>ReleaseBuffer</c>).</summary>
    /// <param name="interleaved">The frames in the format <see cref="Initialize"/> accepted, valid only for the call; empty
    /// for a silent buffer (<c>AUDCLNT_BUFFERFLAGS_SILENT</c>), which queues <paramref name="frames"/> of silence.</param>
    /// <param name="frames">The frames released, at most the buffer size.</param>
    void Submit(ReadOnlySpan<byte> interleaved, int frames);

    /// <summary>Reads the clock (<c>IAudioClock::GetPosition</c>).</summary>
    /// <returns>The frames mixed since the last reset and the QPC time of the latest mixed cycle.</returns>
    ClientPosition Position();
}
