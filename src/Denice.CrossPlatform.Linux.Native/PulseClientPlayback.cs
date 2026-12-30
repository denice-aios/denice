// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// One of DENICE's own playback streams: it receives the server's write requests on the mainloop's thread and splits each
/// into fills of at most the playback's maximum frames, each written into the server's own buffer and filled by the
/// <see cref="IPulsePlaybackSource"/>.
/// </summary>
/// <param name="connection">The connection the stream is on.</param>
/// <param name="playback">The stream's description.</param>
/// <param name="source">What fills the stream.</param>
internal sealed class PulseClientPlayback(PulseConnection connection, PulsePlayback playback, IPulsePlaybackSource source) : IPulseStreamWriter
{
    private readonly int _frameBytes = playback.Channels * sizeof(float);
    private bool _writeRefusedReported;

    /// <summary>Gets the connection the stream is on.</summary>
    internal PulseConnection Connection { get; } = connection;

    /// <summary>Gets or sets the stream, zero until it is created.</summary>
    internal nint Stream { get; set; }

    /// <inheritdoc />
    public void WriteRequested(nint stream, int bytes)
    {
        try
        {
            for (int frames = bytes / _frameBytes; frames > 0;)
            {
                int written = ServiceLookup.Get<IPulseAudio>().StreamWriteInterleaved(stream, Math.Min(frames, playback.MaximumFramesPerFill) * _frameBytes, this);
                if (written < 0 && !_writeRefusedReported)
                {
                    // The server gave no buffer or refused the write: a confirmed output write failure, offered once.
                    _writeRefusedReported = true;
                    _ = source.Failed(new InvalidOperationException("PulseAudio refused a playback write; the browser audio output could not be written."));
                }

                if (written <= 0)
                {
                    return;
                }

                frames -= written / _frameBytes;
            }
        }
        catch (Exception failure) when (source.Failed(failure))
        {
            // Offered to the source: a managed exception must not cross the libpulse callback.
        }
    }

    /// <inheritdoc />
    public void Fill(Span<float> interleaved) => source.Fill(interleaved);
}
