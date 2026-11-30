// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The MP4's AAC track: it turns the recorder's PCM blocks into Core Media sample buffers and appends them to the writer's
/// AAC input. The recorder's shared <see cref="AudioTrack"/> copies the browser's sole
/// output stream into it. The AVFoundation input itself belongs to the hardware writer (<see cref="IAudioInput"/>, DN0104).
/// </summary>
internal sealed class RecordedAudio : IEncodedAudioInput
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int BitRate = 128000;
    private static readonly ICoreMedia Media = CoreMedia.Shared;
    private readonly IAudioInput _input;
    private RetainedObject? _description;
    private bool _disposed;

    private RecordedAudio(IVideoWriter writer)
    {
        _input = writer.AddAudioInput(SampleRate, Channels, BitRate);
        int status = Media.CreatePcmFormat(SampleRate, Channels, out RetainedObject description);
        if (status != 0)
        {
            description.Dispose();
            _input.Dispose();
            Check(status);
        }

        _description = description;
    }

    /// <inheritdoc />
    public bool IsReady => _input.IsReady;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        GC.SuppressFinalize(this);
        _disposed = true;
        _description?.Dispose();
        _description = null;
        _input.Dispose();
    }

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition) => Encode(interleaved, frames, samplePosition);

    /// <inheritdoc />
    public void End() => _input.Finish();

    /// <summary>Creates the AAC input and adds it to the writer before writing begins.</summary>
    /// <param name="writer">The owning MP4 writer.</param>
    /// <returns>The input.</returns>
    internal static IEncodedAudioInput Create(IVideoWriter writer) => new RecordedAudio(writer ?? throw new ArgumentNullException(nameof(writer)));

    private static void Check(int status)
    {
        if (status != 0)
        {
            throw new RecordingException($"Core Media audio recording failed: {status}.");
        }
    }

    private void Encode(float[] interleaved, int frames, long samplePosition)
    {
        int status = Media.CreatePcmSampleBuffer(_description!, interleaved.AsSpan(0, checked(frames * Channels)), Channels, samplePosition, SampleRate, out RetainedObject sampleBuffer);
        using (sampleBuffer)
        {
            Check(status);
            if (!_input.Append(sampleBuffer))
            {
                throw new RecordingException("Cannot append recorded audio sample.");
            }
        }
    }
}
