// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The MP4's AAC track: it turns the recorder's PCM blocks into Core Media sample buffers and appends them to the writer's
/// AAC input, over the track's plain state (<see cref="RecordedAudioState"/>). The recorder's shared
/// <see cref="AudioTrack"/> copies the browser's sole output stream into it. The AVFoundation input itself belongs to the
/// hardware writer (<see cref="IAudioInput"/>, DN0104).
/// </summary>
internal sealed class RecordedAudio : IAudioTrackInput
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int BitRate = 128000;
    private readonly RecordedAudioState _state;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecordedAudio"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    /// <param name="state">The track's state.</param>
    internal RecordedAudio(RecordedAudioState state) => _state = state;

    /// <inheritdoc />
    public bool IsReady => ServiceLookup.Get<IAudioInput>().IsReady(_state.Input);

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition)
    {
        int status = ServiceLookup.Get<ICoreMedia>().CreatePcmSampleBuffer(_state.Description!, interleaved.AsSpan(0, checked(frames * Channels)), Channels, samplePosition, SampleRate, out RetainedObject sampleBuffer);
        using (sampleBuffer)
        {
            Check(status);
            if (!ServiceLookup.Get<IAudioInput>().Append(_state.Input, sampleBuffer))
            {
                throw new RecordingException("Cannot append recorded audio sample.");
            }
        }
    }

    /// <inheritdoc />
    public void Complete() => ServiceLookup.Get<IAudioInput>().Finish(_state.Input);

    /// <summary>Creates the AAC input and adds it to the writer before writing begins.</summary>
    /// <param name="writer">The owning MP4 writer.</param>
    /// <returns>The track's state, disposed with the writer.</returns>
    internal static RecordedAudioState Open(VideoWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        AudioInputState input = ServiceLookup.Get<IVideoWriter>().AddAudioInput(writer, SampleRate, Channels, BitRate);
        int status = ServiceLookup.Get<ICoreMedia>().CreatePcmFormat(SampleRate, Channels, out RetainedObject description);
        if (status != 0)
        {
            description.Dispose();
            input.Dispose();
            Check(status);
        }

        return new RecordedAudioState(input, description);
    }

    private static void Check(int status)
    {
        if (status != 0)
        {
            throw new RecordingException($"Core Media audio recording failed: {status}.");
        }
    }
}
