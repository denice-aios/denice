// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoWriter"/> adapter: the single owner of the AVFoundation MP4 writer, its H.264 real-time
/// input, the pixel-buffer adaptor and the pool's allocation threshold. It is <c>internal</c> with a <c>private</c>
/// constructor and handed out only as its interface. It is the native owner of the AVFoundation <c>AVAsset*</c> family and
/// of the Core Video pixel-buffer pool family (its <c>LibraryImport</c> declarations are its own private members) and
/// reaches every Objective-C object through <see cref="IObjectiveCRuntime"/>.
/// </summary>
internal sealed partial class VideoWriter : IVideoWriter
{
    private const string AvFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const int PixelBufferAllocationLimit = 8;
    private const int BgraPixelFormat = 0x42475241;
    private const int AacFormat = 0x61616320;
    private const long WritingStatus = 1;
    private const string DictionarySelector = "dictionary";
    private const string MutableDictionary = "NSMutableDictionary";

    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private static readonly nint Framework = NativeLibrary.Load(AvFoundation);
    private readonly int _width;
    private readonly int _height;
    private RetainedObject? _writer;
    private RetainedObject? _video;
    private RetainedObject? _adaptor;
    private RetainedObject? _allocationSettings;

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
    public bool IsWriting => Runtime.Call(Writer, "status") == WritingStatus;

    /// <inheritdoc />
    public bool IsReadyForVideo => Runtime.SendBool(Video, Runtime.Selector("isReadyForMoreMediaData"));

    /// <inheritdoc />
    public string ErrorDescription => Describe(Runtime.Call(Writer, "error"));

    private RetainedObject Writer => _writer!;

    private RetainedObject Video => _video!;

    private RetainedObject Adaptor => _adaptor!;

    /// <inheritdoc />
    public IAudioInput AddAudioInput(int sampleRate, int channels, int bitRate)
    {
        nint pool = CreatePool();
        try
        {
            nint settings = Runtime.Call(Runtime.Class(MutableDictionary), DictionarySelector);
            Put(settings, Constant("AVFormatIDKey"), Runtime.NewNumber(AacFormat));
            Put(settings, Constant("AVSampleRateKey"), Runtime.NewNumber(sampleRate));
            Put(settings, Constant("AVNumberOfChannelsKey"), Runtime.NewNumber(channels));
            Put(settings, Constant("AVEncoderBitRateKey"), Runtime.NewNumber(bitRate));
            RetainedObject input = CreateRealTimeInput("AVMediaTypeAudio", settings);
            if (!AddInput(input))
            {
                input.Dispose();
                throw new IOException("The MP4 writer cannot accept AAC audio.");
            }

            return AudioInput.Own(input);
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public bool Start(int fps)
    {
        nint pool = CreatePool();
        try
        {
            Runtime.Send(Writer, Runtime.Selector("setMovieFragmentInterval:"), new PresentationTime(1, 1));
            if (!Runtime.SendBool(Writer, Runtime.Selector("startWriting")))
            {
                return false;
            }

            Runtime.Send(Writer, Runtime.Selector("startSessionAtSourceTime:"), new PresentationTime(0, fps));
            return true;
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public int TryCreatePixelBuffer(out IPixelBuffer? buffer)
    {
        nint pool = Runtime.Call(Adaptor, "pixelBufferPool");
        int result = CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(0, pool, _allocationSettings!, out nint pixelBuffer);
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

        return Runtime.SendBool(Adaptor, Runtime.Selector("appendPixelBuffer:withPresentationTime:"), owned.Handle, new PresentationTime(frameIndex, fps));
    }

    /// <inheritdoc />
    public void FinishVideo() => _ = Runtime.Call(Video, "markAsFinished");

    /// <inheritdoc />
    public bool FinishWriting()
    {
        nint pool = CreatePool();
        try
        {
            return Runtime.SendBool(Writer, Runtime.Selector("finishWriting"));
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public void CancelWriting() => _ = Runtime.Call(Writer, "cancelWriting");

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

    private static nint Constant(string symbol) => Constant(Framework, symbol);

    // Reads an exported framework constant (an object pointer) from a loaded framework this class owns.
    private static nint Constant(nint library, string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, symbol));

    private static nint CreatePool() => Runtime.Call(Runtime.Call(Runtime.Class("NSAutoreleasePool"), "alloc"), "init");

    private static void DrainPool(nint pool) => _ = Runtime.Call(pool, "drain");

    private static void Put(nint dictionary, nint key, nint value) =>
        _ = Runtime.Send(dictionary, Runtime.Selector("setObject:forKey:"), value, key);

    private static string Describe(nint error)
    {
        string detail = Runtime.ReadString(Runtime.Call(error, "localizedDescription")) ?? "Unknown native encoder error";
        string? domain = Runtime.ReadString(Runtime.Call(error, "domain"));
        string? metadata = Runtime.ReadString(Runtime.Call(Runtime.Call(error, "userInfo"), "description"));
        return $"{detail} ({domain} {Runtime.Call(error, "code")}). {metadata}";
    }

    private static RetainedObject CreateRealTimeInput(string mediaType, nint settings)
    {
        nint input = Runtime.Send(Runtime.Class("AVAssetWriterInput"), Runtime.Selector("assetWriterInputWithMediaType:outputSettings:"), Constant(mediaType), settings);
        RetainedObject owned = Runtime.Own(Runtime.Call(input, "retain"));
        _ = Runtime.Call(owned, "setExpectsMediaDataInRealTime:", 1);
        return owned;
    }

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(nint allocator, nint pool, RetainedObject attributes, out nint buffer);

    private bool AddInput(RetainedObject input)
    {
        if (!Runtime.SendBool(Writer, Runtime.Selector("canAddInput:"), input))
        {
            return false;
        }

        _ = Runtime.Send(Writer, Runtime.Selector("addInput:"), input);
        return true;
    }

    private void Initialize(string destination)
    {
        nint fileType = Constant("AVFileTypeMPEG4");
        nint pool = CreatePool();
        try
        {
            nint url = Runtime.Call(Runtime.Class("NSURL"), "fileURLWithPath:", Runtime.NewString(destination));
            nint writer = Runtime.Send(Runtime.Call(Runtime.Class("AVAssetWriter"), "alloc"), Runtime.Selector("initWithURL:fileType:error:"), url, fileType, out nint error);
            _writer = Runtime.Own(writer);
            if (Writer.IsInvalid)
            {
                throw new IOException("Cannot create MP4 recording: " + Describe(error));
            }

            nint settings = Runtime.Call(Runtime.Class(MutableDictionary), DictionarySelector);
            Put(settings, Constant("AVVideoCodecKey"), Constant("AVVideoCodecTypeH264"));
            Put(settings, Constant("AVVideoWidthKey"), Runtime.NewNumber(_width));
            Put(settings, Constant("AVVideoHeightKey"), Runtime.NewNumber(_height));
            _video = CreateRealTimeInput("AVMediaTypeVideo", settings);
            if (!AddInput(Video))
            {
                throw new IOException("The MP4 writer cannot accept H.264 video.");
            }

            nint adaptor = Runtime.Send(Runtime.Class("AVAssetWriterInputPixelBufferAdaptor"), Runtime.Selector("assetWriterInputPixelBufferAdaptorWithAssetWriterInput:sourcePixelBufferAttributes:"), Video, PixelBufferAttributes());
            _adaptor = Runtime.Own(Runtime.Call(adaptor, "retain"));
        }
        finally
        {
            DrainPool(pool);
        }
    }

    private nint PixelBufferAttributes()
    {
        nint framework = NativeLibrary.Load(CoreVideo);
        try
        {
            nint attributes = Runtime.Call(Runtime.Class(MutableDictionary), DictionarySelector);
            Put(attributes, Constant(framework, "kCVPixelBufferPixelFormatTypeKey"), Runtime.NewNumber(BgraPixelFormat));
            Put(attributes, Constant(framework, "kCVPixelBufferWidthKey"), Runtime.NewNumber(_width));
            Put(attributes, Constant(framework, "kCVPixelBufferHeightKey"), Runtime.NewNumber(_height));
            Put(attributes, Constant(framework, "kCVPixelBufferMetalCompatibilityKey"), Runtime.NewNumber(1));
            Put(attributes, Constant(framework, "kCVPixelBufferIOSurfacePropertiesKey"), Runtime.Call(Runtime.Class("NSDictionary"), DictionarySelector));
            nint allocation = Runtime.Call(Runtime.Class(MutableDictionary), DictionarySelector);
            Put(allocation, Constant(framework, "kCVPixelBufferPoolAllocationThresholdKey"), Runtime.NewNumber(PixelBufferAllocationLimit));
            _allocationSettings = Runtime.Own(Runtime.Call(allocation, "retain"));
            return attributes;
        }
        finally
        {
            NativeLibrary.Free(framework);
        }
    }
}
