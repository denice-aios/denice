// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoWriter"/> adapter: the single owner of the AVFoundation MP4 writer, its H.264 real-time
/// input, the pixel-buffer adaptor and the pool's allocation threshold, each writer's objects kept in its
/// <see cref="VideoWriterState"/>. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface. It is the native owner of the AVFoundation <c>AVAsset*</c> family and of the Core
/// Video pixel-buffer pool family (its <c>LibraryImport</c> declarations are its own private members) and reaches every
/// Objective-C object through <see cref="IObjectiveCRuntime"/>.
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

    private static readonly nint Framework = NativeLibrary.Load(AvFoundation);

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoWriter"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal VideoWriter()
    {
    }

    /// <inheritdoc />
    public VideoWriterState Open(string destination, int width, int height)
    {
        var writer = new VideoWriterState(width, height);
        try
        {
            Initialize(writer, destination);
            return writer;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool IsWriting(VideoWriterState writer) => ServiceLookup.Get<IObjectiveCRuntime>().Call(Writer(writer), "status") == WritingStatus;

    /// <inheritdoc />
    public bool IsReadyForVideo(VideoWriterState writer)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(Video(writer), runtime.Selector("isReadyForMoreMediaData"));
    }

    /// <inheritdoc />
    public string ErrorDescription(VideoWriterState writer) => Describe(ServiceLookup.Get<IObjectiveCRuntime>().Call(Writer(writer), "error"));

    /// <inheritdoc />
    public AudioInputState AddAudioInput(VideoWriterState writer, int sampleRate, int channels, int bitRate)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = CreatePool();
        try
        {
            nint settings = runtime.Call(runtime.Class(MutableDictionary), DictionarySelector);
            Put(settings, Constant("AVFormatIDKey"), runtime.NewNumber(AacFormat));
            Put(settings, Constant("AVSampleRateKey"), runtime.NewNumber(sampleRate));
            Put(settings, Constant("AVNumberOfChannelsKey"), runtime.NewNumber(channels));
            Put(settings, Constant("AVEncoderBitRateKey"), runtime.NewNumber(bitRate));
            RetainedObject input = CreateRealTimeInput("AVMediaTypeAudio", settings);
            if (!AddInput(writer, input))
            {
                input.Dispose();
                throw new IOException("The MP4 writer cannot accept AAC audio.");
            }

            return new AudioInputState(input);
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public bool Start(VideoWriterState writer, int fps, int fragmentSeconds)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = CreatePool();
        try
        {
            // PROBE ONLY: 0 leaves movie fragments off (AVAssetWriter's default).
            if (fragmentSeconds > 0)
            {
                runtime.Send(Writer(writer), runtime.Selector("setMovieFragmentInterval:"), new PresentationTime(fragmentSeconds, 1));
            }

            if (!runtime.SendBool(Writer(writer), runtime.Selector("startWriting")))
            {
                return false;
            }

            runtime.Send(Writer(writer), runtime.Selector("startSessionAtSourceTime:"), new PresentationTime(0, fps));
            return true;
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public int TryCreatePixelBuffer(VideoWriterState writer, out PixelBufferState? buffer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        nint pool = ServiceLookup.Get<IObjectiveCRuntime>().Call(Adaptor(writer), "pixelBufferPool");
        int result = CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(0, pool, writer.AllocationSettings!, out nint pixelBuffer);
        buffer = result == 0 ? new PixelBufferState(ServiceLookup.Get<ICoreFoundation>().Own(pixelBuffer), writer.Width, writer.Height) : null;
        return result;
    }

    /// <inheritdoc />
    public bool Append(VideoWriterState writer, PixelBufferState buffer, long frameIndex, int fps)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(Adaptor(writer), runtime.Selector("appendPixelBuffer:withPresentationTime:"), buffer.Handle, new PresentationTime(frameIndex, fps));
    }

    /// <inheritdoc />
    public void FinishVideo(VideoWriterState writer) => _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(Video(writer), "markAsFinished");

    /// <inheritdoc />
    public bool FinishWriting(VideoWriterState writer)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = CreatePool();
        try
        {
            return runtime.SendBool(Writer(writer), runtime.Selector("finishWriting"));
        }
        finally
        {
            DrainPool(pool);
        }
    }

    /// <inheritdoc />
    public void CancelWriting(VideoWriterState writer) => _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(Writer(writer), "cancelWriting");

    private static RetainedObject Writer(VideoWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Writer!;
    }

    private static RetainedObject Video(VideoWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Video!;
    }

    private static RetainedObject Adaptor(VideoWriterState writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Adaptor!;
    }

    private static nint Constant(string symbol) => Constant(Framework, symbol);

    // Reads an exported framework constant (an object pointer) from a loaded framework this class owns.
    private static nint Constant(nint library, string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, symbol));

    private static nint CreatePool()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.Call(runtime.Call(runtime.Class("NSAutoreleasePool"), "alloc"), "init");
    }

    private static void DrainPool(nint pool) => _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(pool, "drain");

    private static void Put(nint dictionary, nint key, nint value)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        _ = runtime.Send(dictionary, runtime.Selector("setObject:forKey:"), value, key);
    }

    private static string Describe(nint error)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        string detail = runtime.ReadString(runtime.Call(error, "localizedDescription")) ?? "Unknown native encoder error";
        string? domain = runtime.ReadString(runtime.Call(error, "domain"));
        string? metadata = runtime.ReadString(runtime.Call(runtime.Call(error, "userInfo"), "description"));
        return $"{detail} ({domain} {runtime.Call(error, "code")}). {metadata}";
    }

    private static RetainedObject CreateRealTimeInput(string mediaType, nint settings)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint input = runtime.Send(runtime.Class("AVAssetWriterInput"), runtime.Selector("assetWriterInputWithMediaType:outputSettings:"), Constant(mediaType), settings);
        RetainedObject owned = runtime.Own(runtime.Call(input, "retain"));
        _ = runtime.Call(owned, "setExpectsMediaDataInRealTime:", 1);
        return owned;
    }

    private static bool AddInput(VideoWriterState writer, RetainedObject input)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        if (!runtime.SendBool(Writer(writer), runtime.Selector("canAddInput:"), input))
        {
            return false;
        }

        _ = runtime.Send(Writer(writer), runtime.Selector("addInput:"), input);
        return true;
    }

    private static void Initialize(VideoWriterState writer, string destination)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint fileType = Constant("AVFileTypeMPEG4");
        nint pool = CreatePool();
        try
        {
            nint url = runtime.Call(runtime.Class("NSURL"), "fileURLWithPath:", runtime.NewString(destination));
            nint created = runtime.Send(runtime.Call(runtime.Class("AVAssetWriter"), "alloc"), runtime.Selector("initWithURL:fileType:error:"), url, fileType, out nint error);
            writer.Writer = runtime.Own(created);
            if (writer.Writer.IsInvalid)
            {
                throw new IOException("Cannot create MP4 recording: " + Describe(error));
            }

            nint settings = runtime.Call(runtime.Class(MutableDictionary), DictionarySelector);
            Put(settings, Constant("AVVideoCodecKey"), Constant("AVVideoCodecTypeH264"));
            Put(settings, Constant("AVVideoWidthKey"), runtime.NewNumber(writer.Width));
            Put(settings, Constant("AVVideoHeightKey"), runtime.NewNumber(writer.Height));
            writer.Video = CreateRealTimeInput("AVMediaTypeVideo", settings);
            if (!AddInput(writer, writer.Video))
            {
                throw new IOException("The MP4 writer cannot accept H.264 video.");
            }

            nint adaptor = runtime.Send(runtime.Class("AVAssetWriterInputPixelBufferAdaptor"), runtime.Selector("assetWriterInputPixelBufferAdaptorWithAssetWriterInput:sourcePixelBufferAttributes:"), writer.Video, PixelBufferAttributes(writer));
            writer.Adaptor = runtime.Own(runtime.Call(adaptor, "retain"));
        }
        finally
        {
            DrainPool(pool);
        }
    }

    private static nint PixelBufferAttributes(VideoWriterState writer)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint framework = NativeLibrary.Load(CoreVideo);
        try
        {
            nint attributes = runtime.Call(runtime.Class(MutableDictionary), DictionarySelector);
            Put(attributes, Constant(framework, "kCVPixelBufferPixelFormatTypeKey"), runtime.NewNumber(BgraPixelFormat));
            Put(attributes, Constant(framework, "kCVPixelBufferWidthKey"), runtime.NewNumber(writer.Width));
            Put(attributes, Constant(framework, "kCVPixelBufferHeightKey"), runtime.NewNumber(writer.Height));
            Put(attributes, Constant(framework, "kCVPixelBufferMetalCompatibilityKey"), runtime.NewNumber(1));
            Put(attributes, Constant(framework, "kCVPixelBufferIOSurfacePropertiesKey"), runtime.Call(runtime.Class("NSDictionary"), DictionarySelector));
            nint allocation = runtime.Call(runtime.Class(MutableDictionary), DictionarySelector);
            Put(allocation, Constant(framework, "kCVPixelBufferPoolAllocationThresholdKey"), runtime.NewNumber(PixelBufferAllocationLimit));
            writer.AllocationSettings = runtime.Own(runtime.Call(allocation, "retain"));
            return attributes;
        }
        finally
        {
            NativeLibrary.Free(framework);
        }
    }

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(nint allocator, nint pool, RetainedObject attributes, out nint buffer);
}
