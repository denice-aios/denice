// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoWriter"/> adapter: the single owner of the AVFoundation MP4 writer, its H.264 real-time
/// input, the pixel-buffer adaptor and the pool's allocation threshold. It is <c>internal</c> with a <c>private</c>
/// constructor and handed out only as its interface.
/// </summary>
internal sealed class VideoWriter : IVideoWriter
{
    private const int PixelBufferAllocationLimit = 8;
    private const int BgraPixelFormat = 0x42475241;
    private const long WritingStatus = 1;
    private const string DictionarySelector = "dictionary";

    private static readonly nint Framework = NativeLibrary.Load(VideoNative.AvFoundation);
    private readonly int _width;
    private readonly int _height;
    private RetainedHandle? _writer;
    private RetainedHandle? _video;
    private RetainedHandle? _adaptor;
    private RetainedHandle? _allocationSettings;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private VideoWriter(string destination, int width, int height)
    {
        _width = width;
        _height = height;
        try
        {
            Initialize(destination);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool IsWriting => VideoNative.Send(Writer, "status") == WritingStatus;

    /// <inheritdoc />
    public bool IsReadyForVideo => VideoNative.BoolMessage(Video, VideoNative.Selector("isReadyForMoreMediaData")) != 0;

    /// <inheritdoc />
    public string ErrorDescription => Describe(VideoNative.Send(Writer, "error"));

    private RetainedHandle Writer => _writer!;

    private RetainedHandle Video => _video!;

    private RetainedHandle Adaptor => _adaptor!;

    /// <inheritdoc />
    [SuppressMessage("Reliability", "S3869", Justification = "addInput: takes the input object pointer; the DangerousAddRef/DangerousRelease pair keeps the caller's handle alive for the duration of the two native calls.")]
    public bool TryAddInput(SafeHandle input)
    {
        ArgumentNullException.ThrowIfNull(input);
        bool added = false;
        input.DangerousAddRef(ref added);
        try
        {
            nint native = input.DangerousGetHandle();
            if (VideoNative.BoolArgument(Writer, VideoNative.Selector("canAddInput:"), native) == 0)
            {
                return false;
            }

            _ = VideoNative.Send(Writer, "addInput:", native);
            return true;
        }
        finally
        {
            if (added)
            {
                input.DangerousRelease();
            }
        }
    }

    /// <inheritdoc />
    public bool Start(int fps)
    {
        nint pool = CreatePool();
        try
        {
            VideoNative.TimeMessage(Writer, VideoNative.Selector("setMovieFragmentInterval:"), new PresentationTime(1, 1));
            if (VideoNative.BoolMessage(Writer, VideoNative.Selector("startWriting")) == 0)
            {
                return false;
            }

            VideoNative.TimeMessage(Writer, VideoNative.Selector("startSessionAtSourceTime:"), new PresentationTime(0, fps));
            return true;
        }
        finally
        {
            _ = VideoNative.Send(pool, "drain");
        }
    }

    /// <inheritdoc />
    public int TryCreatePixelBuffer(out IPixelBuffer? buffer)
    {
        nint pool = VideoNative.Send(Adaptor, "pixelBufferPool");
        int result = VideoNative.CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(0, pool, _allocationSettings!, out nint pixelBuffer);
        buffer = result == 0 ? PixelBuffer.Own(pixelBuffer, _width, _height) : null;
        return result;
    }

    /// <inheritdoc />
    public bool Append(IPixelBuffer buffer, long frameIndex, int fps)
    {
        if (buffer is not PixelBuffer owned)
        {
            throw new ArgumentException("Only a buffer from this writer's pool can be appended.", nameof(buffer));
        }

        return VideoNative.AppendPixelBuffer(Adaptor, VideoNative.Selector("appendPixelBuffer:withPresentationTime:"), owned.Handle, new PresentationTime(frameIndex, fps)) != 0;
    }

    /// <inheritdoc />
    public void FinishVideo() => _ = VideoNative.Send(Video, "markAsFinished");

    /// <inheritdoc />
    public bool FinishWriting()
    {
        nint pool = CreatePool();
        try
        {
            return VideoNative.BoolMessage(Writer, VideoNative.Selector("finishWriting")) != 0;
        }
        finally
        {
            _ = VideoNative.Send(pool, "drain");
        }
    }

    /// <inheritdoc />
    public void CancelWriting() => _ = VideoNative.Send(Writer, "cancelWriting");

    /// <inheritdoc />
    public void Dispose()
    {
        _allocationSettings?.Dispose();
        _adaptor?.Dispose();
        _video?.Dispose();
        _writer?.Dispose();
        _allocationSettings = null;
        _adaptor = null;
        _video = null;
        _writer = null;
    }

    /// <summary>Creates an H.264 MP4 writer for a destination that must not exist yet.</summary>
    /// <param name="destination">The destination file.</param>
    /// <param name="width">The fixed video width.</param>
    /// <param name="height">The fixed video height.</param>
    /// <returns>The writer, not yet started, as its interface.</returns>
    /// <exception cref="IOException">The writer cannot be created or cannot accept H.264 video.</exception>
    internal static IVideoWriter Create(string destination, int width, int height) => new VideoWriter(destination, width, height);

    private static nint Constant(string symbol) => VideoNative.Constant(Framework, symbol);

    private static nint CreatePool() => VideoNative.Send(VideoNative.Send(VideoNative.GetClass("NSAutoreleasePool"), "alloc"), "init");

    private static void Put(nint dictionary, nint key, nint value) =>
        _ = VideoNative.MessageTwo(dictionary, VideoNative.Selector("setObject:forKey:"), value, key);

    private static string Describe(nint error)
    {
        string detail = VideoNative.Text(VideoNative.Send(error, "localizedDescription")) ?? "Unknown native encoder error";
        string? domain = VideoNative.Text(VideoNative.Send(error, "domain"));
        string? metadata = VideoNative.Text(VideoNative.Send(VideoNative.Send(error, "userInfo"), "description"));
        return $"{detail} ({domain} {VideoNative.Send(error, "code")}). {metadata}";
    }

    private void Initialize(string destination)
    {
        nint fileType = Constant("AVFileTypeMPEG4");
        nint pool = CreatePool();
        try
        {
            nint url = VideoNative.Send(VideoNative.GetClass("NSURL"), "fileURLWithPath:", VideoNative.String(destination));
            nint writer = VideoNative.InitializeWriter(VideoNative.Send(VideoNative.GetClass("AVAssetWriter"), "alloc"), VideoNative.Selector("initWithURL:fileType:error:"), url, fileType, out nint error);
            _writer = RetainedHandle.Own(writer);
            if (Writer.IsInvalid)
            {
                throw new IOException("Cannot create MP4 recording: " + Describe(error));
            }

            nint settings = VideoNative.Send(VideoNative.GetClass("NSMutableDictionary"), DictionarySelector);
            Put(settings, Constant("AVVideoCodecKey"), Constant("AVVideoCodecTypeH264"));
            Put(settings, Constant("AVVideoWidthKey"), VideoNative.Number(_width));
            Put(settings, Constant("AVVideoHeightKey"), VideoNative.Number(_height));
            nint video = VideoNative.MessageTwo(VideoNative.GetClass("AVAssetWriterInput"), VideoNative.Selector("assetWriterInputWithMediaType:outputSettings:"), Constant("AVMediaTypeVideo"), settings);
            _video = RetainedHandle.Own(VideoNative.Send(video, "retain"));
            _ = VideoNative.Send(Video, "setExpectsMediaDataInRealTime:", 1);
            if (!TryAddInput(Video))
            {
                throw new IOException("The MP4 writer cannot accept H.264 video.");
            }

            nint adaptor = VideoNative.MessageTwo(VideoNative.GetClass("AVAssetWriterInputPixelBufferAdaptor"), VideoNative.Selector("assetWriterInputPixelBufferAdaptorWithAssetWriterInput:sourcePixelBufferAttributes:"), Video, PixelBufferAttributes());
            _adaptor = RetainedHandle.Own(VideoNative.Send(adaptor, "retain"));
        }
        finally
        {
            _ = VideoNative.Send(pool, "drain");
        }
    }

    private nint PixelBufferAttributes()
    {
        nint framework = NativeLibrary.Load(VideoNative.CoreVideo);
        try
        {
            nint attributes = VideoNative.Send(VideoNative.GetClass("NSMutableDictionary"), DictionarySelector);
            Put(attributes, VideoNative.Constant(framework, "kCVPixelBufferPixelFormatTypeKey"), VideoNative.Number(BgraPixelFormat));
            Put(attributes, VideoNative.Constant(framework, "kCVPixelBufferWidthKey"), VideoNative.Number(_width));
            Put(attributes, VideoNative.Constant(framework, "kCVPixelBufferHeightKey"), VideoNative.Number(_height));
            Put(attributes, VideoNative.Constant(framework, "kCVPixelBufferMetalCompatibilityKey"), VideoNative.Number(1));
            Put(attributes, VideoNative.Constant(framework, "kCVPixelBufferIOSurfacePropertiesKey"), VideoNative.Send(VideoNative.GetClass("NSDictionary"), DictionarySelector));
            nint allocation = VideoNative.Send(VideoNative.GetClass("NSMutableDictionary"), DictionarySelector);
            Put(allocation, VideoNative.Constant(framework, "kCVPixelBufferPoolAllocationThresholdKey"), VideoNative.Number(PixelBufferAllocationLimit));
            _allocationSettings = RetainedHandle.Own(VideoNative.Send(allocation, "retain"));
            return attributes;
        }
        finally
        {
            NativeLibrary.Free(framework);
        }
    }
}
