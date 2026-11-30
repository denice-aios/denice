// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The owned <see cref="IGstMedia"/> adapter and the native owner of libgstreamer, libgstapp, libgstvideo, libgstgl,
/// libgobject and libglib: the packaged GStreamer runtime (GstMedia.Runtime.cs), its pipeline, appsrc and video calls, and
/// GObject properties (GstMedia.Properties.cs). The CUDA steps a call needs (libgstcuda) go through the CUDA owner it is
/// given. Each member is one native step. It is <c>internal</c> with a <c>private</c> constructor and handed out only as
/// its interface.
/// </summary>
internal sealed partial class GstMedia : IGstMedia
{
    /// <summary>The offset of a GstBuffer's presentation timestamp in the pinned 64-bit GStreamer ABI.</summary>
    internal const int BufferPresentationTimeOffset = 72;

    /// <summary>The offset of a GstBuffer's decode timestamp in the pinned 64-bit GStreamer ABI.</summary>
    internal const int BufferDecodeTimeOffset = 80;

    /// <summary>The offset of a GstBuffer's duration in the pinned 64-bit GStreamer ABI.</summary>
    internal const int BufferDurationOffset = 88;

    /// <summary>The offset of a GstMessage's type, right after its 64-byte miniobject header.</summary>
    internal const int MessageTypeOffset = 64;

    private const string CudaContextType = "gst.cuda.context";

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GstMedia()
    {
    }

    /// <inheritdoc />
    public nint NewPipeline(string name) => GstNewPipeline(!string.IsNullOrEmpty(name) ? name : throw new ArgumentException("A pipeline needs a name.", nameof(name)));

    /// <inheritdoc />
    public nint Bus(nint pipeline) => GstGetBus(Required(pipeline));

    /// <inheritdoc />
    public bool AddToPipeline(nint pipeline, nint element) => GstAddElement(Required(pipeline), Required(element)) != 0;

    /// <inheritdoc />
    public nint CreateElement(string factory, string plugin, string name) => CreatePackagedElement(factory, plugin, name);

    /// <inheritdoc />
    public bool Link(nint source, nint destination) => GstLink(Required(source), Required(destination)) != 0;

    /// <inheritdoc />
    public bool ConfigureLiveSource(nint source, string caps, ulong maximumBuffers)
    {
        nint parsed = GstCapsFromString(caps);
        if (parsed == 0)
        {
            return false;
        }

        try
        {
            GstSetSourceCaps(source, parsed);
            PropertySetEnum(source, "format", 3);
            PropertySetBoolean(source, "is-live", true);
            PropertySetBoolean(source, "block", false);
            PropertySetBoolean(source, "do-timestamp", false);
            PropertySetBoolean(source, "emit-signals", false);
            PropertySetUInt64(source, "max-buffers", maximumBuffers);
            PropertySetUInt64(source, "max-bytes", 0);
            PropertySetUInt64(source, "max-time", 0);
            return true;
        }
        finally
        {
            GstUnrefMiniObject(parsed);
        }
    }

    /// <inheritdoc />
    public void SetInt(nint element, string name, int value) => PropertySetInt(element, name, value);

    /// <inheritdoc />
    public void SetFileDescriptor(nint element, string name, SafeFileHandle file)
    {
        ArgumentNullException.ThrowIfNull(file);
        ObjectDisposedException.ThrowIf(file.IsClosed || file.IsInvalid, file);
        PropertySet(element, name, file, 24, GObjectSetDescriptor);
    }

    /// <inheritdoc />
    public void SetUInt(nint element, string name, uint value) => PropertySetUInt(element, name, value);

    /// <inheritdoc />
    public void SetBoolean(nint element, string name, bool value) => PropertySetBoolean(element, name, value);

    /// <inheritdoc />
    public uint? ReadUInt(nint instance, string name, bool requireReadOnly) => PropertyReadUInt(instance, name, requireReadOnly);

    /// <inheritdoc />
    public bool SetState(nint element, int state) => GstSetState(Required(element), state) != 0;

    /// <inheritdoc />
    public int GetState(nint element, out int current, ulong timeoutNanoseconds) => GstGetState(element, out current, out _, timeoutNanoseconds);

    /// <inheritdoc />
    public ulong QueuedBuffers(nint source) => GstQueuedBuffers(Required(source));

    /// <inheritdoc />
    public int PushCudaFrame(nint source, ICudaFrame frame, ICudaDriver cuda, ulong timestamp, ulong duration)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(cuda);
        nint buffer = GstNewBuffer();
        if (buffer == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate a recording buffer.");
        }

        nint memory = 0;
        try
        {
            memory = WrapRgbaFrame(frame, cuda);
            GstAppendMemory(buffer, memory);
            memory = 0;
            SetTiming(buffer, timestamp, duration);
            nint submitted = buffer;
            buffer = 0;
            return GstPushBuffer(source, submitted);
        }
        finally
        {
            if (buffer != 0)
            {
                GstUnrefMiniObject(buffer);
            }

            if (memory != 0)
            {
                GstUnrefMiniObject(memory);
            }
        }
    }

    /// <inheritdoc />
    public int PushSamples(nint source, float[] interleaved, nuint bytes, ulong timestamp, ulong duration)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        if (bytes > (nuint)interleaved.Length * sizeof(float))
        {
            throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "The copy is larger than the samples.");
        }

        nint buffer = GstNewAllocatedBuffer(0, bytes, 0);
        if (buffer == 0)
        {
            throw new IOException("GStreamer could not allocate a recording audio buffer.");
        }

        try
        {
            // gst_buffer_fill copies into GStreamer's own memory before it returns.
            if (GstFillBuffer(buffer, 0, interleaved, bytes) != bytes)
            {
                throw new IOException("GStreamer could not fill a recording audio buffer.");
            }

            SetTiming(buffer, timestamp, duration);
        }
        catch
        {
            GstUnrefMiniObject(buffer);
            throw;
        }

        // gst_app_src_push_buffer takes the buffer whatever it returns.
        return GstPushBuffer(source, buffer);
    }

    /// <inheritdoc />
    public int EndStream(nint source) => GstEndStream(Required(source));

    /// <inheritdoc />
    public nint PopMessage(nint bus, ulong timeoutNanoseconds, uint types) => GstPopBus(Required(bus), timeoutNanoseconds, types);

    /// <inheritdoc />
    public uint MessageType(nint message) => unchecked((uint)Marshal.ReadInt32(message, MessageTypeOffset));

    /// <inheritdoc />
    public string? ErrorText(nint message)
    {
        GstParseError(message, out nint error, out nint debug);
        try
        {
            return ReadErrorText(error);
        }
        finally
        {
            GstFree(debug);
        }
    }

    /// <inheritdoc />
    public void ReleaseMessage(nint message) => GstUnrefMiniObject(Required(message));

    /// <inheritdoc />
    public void Release(nint instance) => GstUnref(Required(instance));

    /// <inheritdoc />
    public IReadOnlyList<string> H264Factories(string inputCaps)
    {
        nint input = GstCapsFromString(inputCaps);
        nint output = GstCapsFromString("video/x-h264");
        nint features = GstGetPluginFeatures(GstGetRegistry(), "nvcodec");
        try
        {
            if (input == 0 || output == 0)
            {
                throw new InvalidOperationException("GStreamer could not describe the recording media caps.");
            }

            var names = new List<string>();
            nuint factoryType = GstElementFactoryType();
            for (nint node = features; node != 0; node = Marshal.ReadIntPtr(node, 8))
            {
                nint feature = Marshal.ReadIntPtr(node);
                if (GObjectIsInstance(feature, factoryType) != 0
                    && GstFactoryAcceptsInput(feature, input) != 0
                    && GstFactoryProducesOutput(feature, output) != 0)
                {
                    names.Add(ReadName(feature));
                }
            }

            return names;
        }
        finally
        {
            if (features != 0)
            {
                GstFreePluginFeatures(features);
            }

            if (output != 0)
            {
                GstUnrefMiniObject(output);
            }

            if (input != 0)
            {
                GstUnrefMiniObject(input);
            }
        }
    }

    /// <inheritdoc />
    public void ShareCudaContext(nint element, nint cudaContext, ICudaDriver cuda)
    {
        ArgumentNullException.ThrowIfNull(cuda);
        nint context = cuda.NewContextMessage(cudaContext);
        if (context == 0)
        {
            throw new InvalidOperationException("GStreamer could not share the recording CUDA context.");
        }

        try
        {
            GstSetContext(element, context);
        }
        finally
        {
            GstUnrefMiniObject(context);
        }
    }

    /// <inheritdoc />
    public void RefSink(nint element) => _ = GstRefSink(Required(element));

    /// <inheritdoc />
    public bool QueryCudaContext(nint element, out nint cudaContext)
    {
        cudaContext = 0;
        nint query = GstNewContextQuery(CudaContextType);
        if (query == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate a CUDA context query.");
        }

        try
        {
            if (GstQueryElement(element, query) == 0)
            {
                return false;
            }

            GstParseContextQuery(query, out nint context);
            nint structure = context == 0 ? 0 : GstContextStructure(context);
            nint value = structure == 0 ? 0 : GstStructureValue(structure, CudaContextType);
            cudaContext = value == 0 ? 0 : GObjectGetObject(value);
            return true;
        }
        finally
        {
            GstUnrefMiniObject(query);
        }
    }

    /// <summary>Initializes the packaged media runtime under a published directory and creates the adapter on it.</summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    /// <returns>The adapter, as its interface.</returns>
    internal static IGstMedia Create(string baseDirectory)
    {
        InitializeRuntime(baseDirectory);
        return new GstMedia();
    }

    // Every native handle a wrapper passes on must be a real one: a zero handle is a programming error caught here, not a
    // crash inside the driver.
    private static nint Required(nint handle, [CallerArgumentExpression(nameof(handle))] string? name = null) =>
        handle != 0 ? handle : throw new ArgumentException("A native handle is required.", name);

    // Writes only the public timestamp fields of a newly owned, writable GstBuffer, at their pinned 64-bit offsets.
    private static void SetTiming(nint buffer, ulong timestamp, ulong duration)
    {
        Marshal.WriteInt64(buffer, BufferPresentationTimeOffset, unchecked((long)timestamp));
        Marshal.WriteInt64(buffer, BufferDecodeTimeOffset, -1);
        Marshal.WriteInt64(buffer, BufferDurationOffset, unchecked((long)duration));
    }

    // Describes the RGBA device frame (libgstvideo, owned here) and has the CUDA owner wrap it (libgstcuda).
    private static nint WrapRgbaFrame(ICudaFrame frame, ICudaDriver cuda)
    {
        nint info = GstNewVideoInfo();
        if (info == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate video metadata.");
        }

        try
        {
            int format = GstParseVideoFormat("RGBA");
            if (format == 0 || GstSetVideoFormat(info, format, (uint)frame.Width, (uint)frame.Height) == 0)
            {
                throw new NotSupportedException("GStreamer could not describe the RGBA device frame.");
            }

            return cuda.WrapFrame(frame, info);
        }
        finally
        {
            GstFreeVideoInfo(info);
        }
    }

    private static string ReadName(nint feature)
    {
        nint name = GstGetObjectName(feature);
        try
        {
            return Marshal.PtrToStringUTF8(name) ?? throw new InvalidOperationException("GStreamer returned an unnamed encoder factory.");
        }
        finally
        {
            GstFree(name);
        }
    }
}
