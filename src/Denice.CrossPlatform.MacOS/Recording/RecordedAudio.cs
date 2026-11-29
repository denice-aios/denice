// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>The MP4's AAC track input: the shared <see cref="AudioTrack"/> copies the browser's sole output stream into it.</summary>
internal sealed class RecordedAudio : IAudioTrackInput, IDisposable
{
    private readonly MediaHandle _input;
    private readonly AudioTrack _track;
    private MediaHandle? _description;
    private bool _disposed;

    private RecordedAudio(MediaHandle writer, nint framework, TimeProvider clock)
    {
        _track = AudioTrack.Create(this, clock);
        nint settings = RecordingNative.Send(RecordingNative.GetClass("NSMutableDictionary"), "dictionary");
        Set(settings, framework, "AVFormatIDKey", 0x61616320);
        Set(settings, framework, "AVSampleRateKey", 48000);
        Set(settings, framework, "AVNumberOfChannelsKey", 2);
        Set(settings, framework, "AVEncoderBitRateKey", 128000);
        nint input = RecordingNative.MessageTwo(RecordingNative.GetClass("AVAssetWriterInput"), RecordingNative.Selector("assetWriterInputWithMediaType:outputSettings:"), RecordingNative.Constant(framework, "AVMediaTypeAudio"), settings);
        _input = MediaHandle.Own(RecordingNative.Send(input, "retain"));
        _ = RecordingNative.Send(_input, "setExpectsMediaDataInRealTime:", 1);
        if (RecordingNative.BoolArgument(writer, RecordingNative.Selector("canAddInput:"), _input) == 0)
        {
            Dispose();
            throw new IOException("The MP4 writer cannot accept AAC audio.");
        }

        _ = RecordingNative.Send(writer, "addInput:", _input);
        var format = new AudioStreamFormat(48000, 2);
        Check(AudioNative.CMAudioFormatDescriptionCreate(0, in format, 0, 0, 0, 0, 0, out nint description));
        _description = MediaHandle.Own(description, coreFoundation: true);
    }

    /// <inheritdoc />
    public bool IsReady => RecordingNative.BoolMessage(_input, RecordingNative.Selector("isReadyForMoreMediaData")) != 0;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        GC.SuppressFinalize(this);
        _disposed = true;
        _track.Clear();
        _description?.Dispose();
        _description = null;
        _input.Dispose();
    }

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition) => Encode(interleaved, frames, samplePosition);

    /// <inheritdoc />
    public void End() => _ = RecordingNative.Send(_input, "markAsFinished");

    /// <summary>Creates the encoder audio input before writing begins.</summary>
    /// <param name="writer">The owning asset writer.</param>
    /// <param name="framework">The loaded AVFoundation framework.</param>
    /// <param name="clock">The shared recording clock.</param>
    /// <returns>The native result.</returns>
    internal static RecordedAudio Create(MediaHandle writer, nint framework, TimeProvider clock) => new(writer, framework, clock);

    /// <summary>Copies and appends the browser audio samples.</summary>
    /// <param name="planes">The array of planar float channel pointers.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The samples per channel.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="samplePosition">The first sample timestamp.</param>
    internal void Append(nint planes, int channels, int frames, int sampleRate, long samplePosition) => _track.Append(planes, channels, frames, sampleRate, samplePosition);

    /// <summary>Submits queued PCM while the native encoder can accept it.</summary>
    internal void Drain() => _track.Drain();

    /// <summary>Extends known inactive output with silence without allocating a gap-sized buffer.</summary>
    /// <param name="samplePosition">The end of the known silent interval.</param>
    internal void AdvanceSilenceTo(long samplePosition) => _track.AdvanceSilenceTo(samplePosition);

    /// <summary>Drains captured PCM before marking the track complete.</summary>
    internal void Finish() => _track.Finish();

    private static void Set(nint settings, nint framework, string key, long value) =>
        _ = RecordingNative.MessageTwo(settings, RecordingNative.Selector("setObject:forKey:"), RecordingNative.Number(value), RecordingNative.Constant(framework, key));

    private static void Check(int status)
    {
        if (status != 0)
        {
            throw new IOException($"Core Media audio recording failed: {status}.");
        }
    }

    private void Encode(float[] interleaved, int frames, long samplePosition)
    {
        nuint bytes = checked((nuint)frames * 8);
        Check(AudioNative.CMBlockBufferCreateWithMemoryBlock(0, 0, bytes, 0, 0, 0, bytes, 1, out nint block));
        try
        {
            GCHandle pinned = GCHandle.Alloc(interleaved, GCHandleType.Pinned);
            try
            {
                Check(AudioNative.CMBlockBufferReplaceDataBytes(pinned.AddrOfPinnedObject(), block, 0, bytes));
            }
            finally
            {
                pinned.Free();
            }

            var timing = new AudioSampleTiming(samplePosition, 48000);
            nuint sampleSize = 8;
            Check(AudioNative.CMSampleBufferCreateReady(0, block, _description!, frames, 1, in timing, 1, in sampleSize, out nint sampleBuffer));
            try
            {
                if (RecordingNative.BoolArgument(_input, RecordingNative.Selector("appendSampleBuffer:"), sampleBuffer) == 0)
                {
                    throw new IOException("Cannot append recorded audio sample.");
                }
            }
            finally
            {
                RecordingNative.CFRelease(sampleBuffer);
            }
        }
        finally
        {
            RecordingNative.CFRelease(block);
        }
    }
}
