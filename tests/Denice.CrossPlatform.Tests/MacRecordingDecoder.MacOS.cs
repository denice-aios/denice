// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Mac fixtures' recording decoder: AVFoundation, which the recording run already loaded, through the Objective-C
/// runtime and native memory owners, which make every native call. Decoded samples and pixels are copied into pinned
/// managed arrays.
/// </summary>
internal sealed class MacRecordingDecoder : IRecordingDecoder
{
    /// <summary>The Core Media timescale the frame's time is asked at: 600, the common multiple of the video rates.</summary>
    private const int Timescale = 600;

    /// <summary><c>NSBitmapFormatAlphaFirst</c>: the alpha byte leads each pixel.</summary>
    private const long AlphaFirst = 1;

    private MacRecordingDecoder()
    {
    }

    /// <summary>Gets the decoder.</summary>
    internal static MacRecordingDecoder Shared { get; } = new();

    /// <inheritdoc />
    public float[] DecodeLeftChannel(string recording)
    {
        float[] left = DecodeLeftChannel(recording, out int sampleRate);
        Assert.Equal(RecordingAudioTimeline.SampleRate, sampleRate);
        return left;
    }

    /// <summary>
    /// Decodes the frame at a time exactly (no tolerance either side) with AVAssetImageGenerator. Its
    /// <c>copyCGImageAtTime:actualTime:error:</c> takes a Core Media time by value, so it is sent through an NSInvocation,
    /// whose arguments are copied from pinned memory: the time, and null for the actual time and the error. The image is
    /// read back through NSBitmapImageRep's bitmap data, 8 bits a sample, and each pixel's brightness is the mean of its
    /// three colour samples.
    /// </summary>
    /// <param name="recording">The MP4.</param>
    /// <param name="seconds">The time, in seconds from the recording's start.</param>
    /// <returns>The frame.</returns>
    public LumaFrame DecodeFrame(string recording, double seconds)
    {
        IObjectiveCRuntime runtime = ObjectiveCRuntime.Shared;
        nint generatorClass = runtime.Class("AVAssetImageGenerator");
        Assert.True(generatorClass != 0, "AVFoundation is not loaded; the recording run loads it.");
        nint url = runtime.Call(runtime.Class("NSURL"), "fileURLWithPath:", runtime.NewString(recording));
        nint asset = runtime.Send(runtime.Class("AVURLAsset"), runtime.Selector("URLAssetWithURL:options:"), url, 0);
        Assert.True(asset != 0, "AVURLAsset could not open the recording.");
        nint generator = runtime.Call(runtime.Call(generatorClass, "alloc"), "initWithAsset:", asset);
        Assert.True(generator != 0, "AVAssetImageGenerator could not take the recording.");
        nint image = 0;
        nint bitmap = 0;
        try
        {
            using (RetainedObject owned = runtime.Own(runtime.Call(generator, "retain")))
            {
                var exactly = new PresentationTime(0, 1);
                runtime.Send(owned, runtime.Selector("setRequestedTimeToleranceBefore:"), exactly);
                runtime.Send(owned, runtime.Selector("setRequestedTimeToleranceAfter:"), exactly);
            }

            image = CopyImage(runtime, generator, new PresentationTime((long)Math.Round(seconds * Timescale), Timescale));
            Assert.True(image != 0, string.Create(CultureInfo.InvariantCulture, $"AVAssetImageGenerator decoded no frame at {seconds:F2} s."));
            bitmap = runtime.Call(runtime.Call(runtime.Class("NSBitmapImageRep"), "alloc"), "initWithCGImage:", image);
            Assert.True(bitmap != 0, "NSBitmapImageRep could not hold the decoded frame.");
            return Brightness(runtime, bitmap);
        }
        finally
        {
            runtime.Release(bitmap);
            runtime.Release(image);
            runtime.Release(generator);
        }
    }

    /// <summary>
    /// Decodes the recording's audio with AVFoundation's AVAudioFile into the left channel's float samples at the track's
    /// rate.
    /// </summary>
    /// <param name="recording">The MP4.</param>
    /// <param name="sampleRate">The track's rate.</param>
    /// <returns>The left channel's samples.</returns>
    internal static float[] DecodeLeftChannel(string recording, out int sampleRate)
    {
        IObjectiveCRuntime runtime = ObjectiveCRuntime.Shared;
        nint fileClass = runtime.Class("AVAudioFile");
        Assert.True(fileClass != 0, "AVFAudio is not loaded; the recording run loads it with AVFoundation.");
        nint url = runtime.Call(runtime.Class("NSURL"), "fileURLWithPath:", runtime.NewString(recording));

        // A null error pointer: a failure returns nil, checked below.
        nint file = runtime.Send(runtime.Call(fileClass, "alloc"), runtime.Selector("initForReading:error:"), url, 0);
        Assert.True(file != 0, "AVAudioFile could not open the recording's audio track.");
        nint buffer = 0;
        try
        {
            nint format = runtime.Call(file, "processingFormat");
            long length = runtime.Call(file, "length");
            using (RetainedObject retainedFormat = runtime.Own(runtime.Call(format, "retain")))
            {
                sampleRate = (int)Math.Round(runtime.SendDouble(retainedFormat, runtime.Selector("sampleRate")));
            }

            buffer = runtime.Send(runtime.Call(runtime.Class("AVAudioPCMBuffer"), "alloc"), runtime.Selector("initWithPCMFormat:frameCapacity:"), format, (nint)length);
            Assert.True(buffer != 0, "AVAudioPCMBuffer could not hold the recording's audio.");
            _ = runtime.Send(file, runtime.Selector("readIntoBuffer:error:"), buffer, 0);
            int frames = (int)(runtime.Call(buffer, "frameLength") & 0xFFFFFFFF);
            Assert.True(frames > 0, "AVAudioFile decoded no audio frames.");
            nint[] channels = new nint[1];
            float[] samples = new float[frames];
            CopyFromNative(runtime.Call(buffer, "floatChannelData"), channels, IntPtr.Size);
            CopyFromNative(channels[0], samples, frames * sizeof(float));
            return samples;
        }
        finally
        {
            runtime.Release(buffer);
            runtime.Release(file);
        }
    }

    /// <summary>Sends <c>copyCGImageAtTime:actualTime:error:</c> through an NSInvocation.</summary>
    /// <returns>The copied image, owned by the caller, or zero.</returns>
    private static nint CopyImage(IObjectiveCRuntime runtime, nint generator, PresentationTime time)
    {
        nint selector = runtime.Selector("copyCGImageAtTime:actualTime:error:");
        nint invocation = runtime.Call(runtime.Class("NSInvocation"), "invocationWithMethodSignature:", runtime.Call(generator, "methodSignatureForSelector:", selector));
        Assert.True(invocation != 0, "No invocation could be made for copyCGImageAtTime:actualTime:error:.");
        _ = runtime.Call(invocation, "setSelector:", selector);
        _ = runtime.Call(invocation, "setTarget:", generator);
        PresentationTime[] times = [time];
        nint[] none = [0];
        nint[] result = [0];
        GCHandle pinnedTime = GCHandle.Alloc(times, GCHandleType.Pinned);
        GCHandle pinnedNone = GCHandle.Alloc(none, GCHandleType.Pinned);
        GCHandle pinnedResult = GCHandle.Alloc(result, GCHandleType.Pinned);
        try
        {
            nint setArgument = runtime.Selector("setArgument:atIndex:");
            _ = runtime.Send(invocation, setArgument, pinnedTime.AddrOfPinnedObject(), 2);
            _ = runtime.Send(invocation, setArgument, pinnedNone.AddrOfPinnedObject(), 3);
            _ = runtime.Send(invocation, setArgument, pinnedNone.AddrOfPinnedObject(), 4);
            _ = runtime.Call(invocation, "invoke");
            _ = runtime.Call(invocation, "getReturnValue:", pinnedResult.AddrOfPinnedObject());
        }
        finally
        {
            pinnedResult.Free();
            pinnedNone.Free();
            pinnedTime.Free();
        }

        return result[0];
    }

    /// <summary>Reads an image's bitmap data, 8 bits a sample and four bytes a pixel, as brightness.</summary>
    private static LumaFrame Brightness(IObjectiveCRuntime runtime, nint bitmap)
    {
        int width = checked((int)runtime.Call(bitmap, "pixelsWide"));
        int height = checked((int)runtime.Call(bitmap, "pixelsHigh"));
        int stride = checked((int)runtime.Call(bitmap, "bytesPerRow"));
        Assert.Equal(32, (int)runtime.Call(bitmap, "bitsPerPixel"));
        Assert.Equal(8, (int)runtime.Call(bitmap, "bitsPerSample"));
        Assert.False(runtime.SendBool(bitmap, runtime.Selector("isPlanar")), "The decoded frame is planar.");
        int colour = (runtime.Call(bitmap, "bitmapFormat") & AlphaFirst) != 0 ? 1 : 0;
        byte[] pixels = new byte[checked(stride * height)];
        CopyFromNative(runtime.Call(bitmap, "bitmapData"), pixels, pixels.Length);
        byte[] luma = new byte[checked(width * height)];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int pixel = (y * stride) + (x * 4) + colour;
                luma[(y * width) + x] = (byte)((pixels[pixel] + pixels[pixel + 1] + pixels[pixel + 2]) / 3);
            }
        }

        return new LumaFrame(width, height, luma);
    }

    private static void CopyFromNative<T>(nint source, T[] destination, int bytes)
        where T : unmanaged
    {
        GCHandle pinned = GCHandle.Alloc(destination, GCHandleType.Pinned);
        try
        {
            NativeMemoryCopier.Shared.CopyRows(pinned.AddrOfPinnedObject(), bytes, source, bytes, bytes, 1);
        }
        finally
        {
            pinned.Free();
        }
    }
}
