// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Hardware.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The MP4's AAC track input on the AVFoundation writer: Core Media sample buffers appended to an
/// <c>AVAssetWriterInput</c>. The recorder's shared <see cref="Denice.CrossPlatform.Recording.AudioTrack"/> copies the
/// browser's sole output stream into it. Audio stays in this assembly; it reaches the hardware video writer only to add
/// its input before writing starts.
/// </summary>
internal sealed class RecordedAudio : IEncodedAudioInput
{
    private static readonly nint Framework = NativeLibrary.Load(RecordingNative.AvFoundation);
    private readonly MediaHandle _input;
    private MediaHandle? _description;
    private bool _disposed;

    private RecordedAudio(IVideoWriter writer)
    {
        nint pool = RecordingNative.Send(RecordingNative.Send(RecordingNative.GetClass("NSAutoreleasePool"), "alloc"), "init");
        try
        {
            nint settings = RecordingNative.Send(RecordingNative.GetClass("NSMutableDictionary"), "dictionary");
            Set(settings, "AVFormatIDKey", 0x61616320);
            Set(settings, "AVSampleRateKey", 48000);
            Set(settings, "AVNumberOfChannelsKey", 2);
            Set(settings, "AVEncoderBitRateKey", 128000);
            nint input = RecordingNative.MessageTwo(RecordingNative.GetClass("AVAssetWriterInput"), RecordingNative.Selector("assetWriterInputWithMediaType:outputSettings:"), RecordingNative.Constant(Framework, "AVMediaTypeAudio"), settings);
            _input = MediaHandle.Own(RecordingNative.Send(input, "retain"));
            _ = RecordingNative.Send(_input, "setExpectsMediaDataInRealTime:", 1);
        }
        finally
        {
            _ = RecordingNative.Send(pool, "drain");
        }

        if (!writer.TryAddInput(_input))
        {
            Dispose();
            throw new IOException("The MP4 writer cannot accept AAC audio.");
        }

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
        _description?.Dispose();
        _description = null;
        _input.Dispose();
    }

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition) => Encode(interleaved, frames, samplePosition);

    /// <inheritdoc />
    public void End() => _ = RecordingNative.Send(_input, "markAsFinished");

    /// <summary>Creates the AAC input and adds it to the writer before writing begins.</summary>
    /// <param name="writer">The owning MP4 writer.</param>
    /// <returns>The input.</returns>
    internal static IEncodedAudioInput Create(IVideoWriter writer) => new RecordedAudio(writer ?? throw new ArgumentNullException(nameof(writer)));

    private static void Set(nint settings, string key, long value) =>
        _ = RecordingNative.MessageTwo(settings, RecordingNative.Selector("setObject:forKey:"), RecordingNative.Number(value), RecordingNative.Constant(Framework, key));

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
