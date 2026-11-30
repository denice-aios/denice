// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The owned <see cref="IGstMedia"/> adapter over the packaged GStreamer runtime (<see cref="GstRuntime"/>), its pipeline,
/// appsrc and video calls, GObject properties (<see cref="GstProperties"/>) and the CUDA memory wrapper
/// (<see cref="GstCudaMemory"/>). Stateless: each member is one native step. It is <c>internal</c> with a <c>private</c>
/// constructor and handed out only as its interface.
/// </summary>
internal sealed class GstMedia : IGstMedia
{
    private const string CudaContextType = "gst.cuda.context";

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GstMedia()
    {
    }

    /// <inheritdoc />
    public nint NewPipeline(string name) => GstPipelineNative.NewPipeline(name);

    /// <inheritdoc />
    public nint Bus(nint pipeline) => GstPipelineNative.GetBus(pipeline);

    /// <inheritdoc />
    public bool AddToPipeline(nint pipeline, nint element) => GstPipelineNative.AddElement(pipeline, element) != 0;

    /// <inheritdoc />
    public nint CreateElement(string factory, string plugin, string name) => GstRuntime.CreateElement(factory, plugin, name);

    /// <inheritdoc />
    public bool Link(nint source, nint destination) => GstPipelineNative.Link(source, destination) != 0;

    /// <inheritdoc />
    public bool ConfigureLiveSource(nint source, string caps, ulong maximumBuffers)
    {
        nint parsed = GstNative.CapsFromString(caps);
        if (parsed == 0)
        {
            return false;
        }

        try
        {
            GstPipelineNative.ConfigureLiveSource(source, parsed, maximumBuffers);
            return true;
        }
        finally
        {
            GstNative.UnrefMiniObject(parsed);
        }
    }

    /// <inheritdoc />
    public void SetInt(nint element, string name, int value) => GstProperties.SetInt(element, name, value);

    /// <inheritdoc />
    public void SetUInt(nint element, string name, uint value) => GstProperties.SetUInt(element, name, value);

    /// <inheritdoc />
    public void SetBoolean(nint element, string name, bool value) => GstProperties.SetBoolean(element, name, value);

    /// <inheritdoc />
    public uint? ReadUInt(nint instance, string name, bool requireReadOnly) => GstProperties.ReadUInt(instance, name, requireReadOnly);

    /// <inheritdoc />
    public bool SetState(nint element, int state) => GstPipelineNative.SetState(element, state) != 0;

    /// <inheritdoc />
    public int GetState(nint element, out int current, ulong timeoutNanoseconds) => GstPipelineNative.GetState(element, out current, out _, timeoutNanoseconds);

    /// <inheritdoc />
    public ulong QueuedBuffers(nint source) => GstPipelineNative.QueuedBuffers(source);

    /// <inheritdoc />
    public int PushCudaFrame(nint source, ICudaFrame frame, ulong timestamp, ulong duration)
    {
        nint buffer = GstPipelineNative.NewBuffer();
        if (buffer == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate a recording buffer.");
        }

        nint memory = 0;
        try
        {
            memory = GstCudaMemory.Create(frame);
            GstPipelineNative.AppendMemory(buffer, memory);
            memory = 0;
            GstPipelineNative.SetTiming(buffer, timestamp, duration);
            nint submitted = buffer;
            buffer = 0;
            return GstPipelineNative.PushBuffer(source, submitted);
        }
        finally
        {
            if (buffer != 0)
            {
                GstNative.UnrefMiniObject(buffer);
            }

            if (memory != 0)
            {
                GstNative.UnrefMiniObject(memory);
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

        nint buffer = GstPipelineNative.NewAllocatedBuffer(0, bytes, 0);
        if (buffer == 0)
        {
            throw new IOException("GStreamer could not allocate a recording audio buffer.");
        }

        try
        {
            // gst_buffer_fill copies into GStreamer's own memory before it returns.
            if (GstPipelineNative.FillBuffer(buffer, 0, interleaved, bytes) != bytes)
            {
                throw new IOException("GStreamer could not fill a recording audio buffer.");
            }

            GstPipelineNative.SetTiming(buffer, timestamp, duration);
        }
        catch
        {
            GstNative.UnrefMiniObject(buffer);
            throw;
        }

        // gst_app_src_push_buffer takes the buffer whatever it returns.
        return GstPipelineNative.PushBuffer(source, buffer);
    }

    /// <inheritdoc />
    public int EndStream(nint source) => GstPipelineNative.EndStream(source);

    /// <inheritdoc />
    public nint PopMessage(nint bus, ulong timeoutNanoseconds, uint types) => GstPipelineNative.PopBus(bus, timeoutNanoseconds, types);

    /// <inheritdoc />
    public uint MessageType(nint message) => GstPipelineNative.MessageType(message);

    /// <inheritdoc />
    public string? ErrorText(nint message)
    {
        GstPipelineNative.ParseError(message, out nint error, out nint debug);
        try
        {
            return GstRuntime.ReadErrorText(error);
        }
        finally
        {
            GstNative.Free(debug);
        }
    }

    /// <inheritdoc />
    public void ReleaseMessage(nint message) => GstNative.UnrefMiniObject(message);

    /// <inheritdoc />
    public void Release(nint instance) => GstNative.Unref(instance);

    /// <inheritdoc />
    public IReadOnlyList<string> H264Factories(string inputCaps)
    {
        nint input = GstNative.CapsFromString(inputCaps);
        nint output = GstNative.CapsFromString("video/x-h264");
        nint features = GstNative.GetPluginFeatures(GstNative.GetRegistry(), "nvcodec");
        try
        {
            if (input == 0 || output == 0)
            {
                throw new InvalidOperationException("GStreamer could not describe the recording media caps.");
            }

            var names = new List<string>();
            nuint factoryType = GstNative.ElementFactoryType();
            for (nint node = features; node != 0; node = Marshal.ReadIntPtr(node, 8))
            {
                nint feature = Marshal.ReadIntPtr(node);
                if (GObjectNative.IsInstance(feature, factoryType) != 0
                    && GstNative.FactoryAcceptsInput(feature, input) != 0
                    && GstNative.FactoryProducesOutput(feature, output) != 0)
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
                GstNative.FreePluginFeatures(features);
            }

            if (output != 0)
            {
                GstNative.UnrefMiniObject(output);
            }

            if (input != 0)
            {
                GstNative.UnrefMiniObject(input);
            }
        }
    }

    /// <inheritdoc />
    public void ShareCudaContext(nint element, nint cudaContext)
    {
        nint context = GstNative.NewCudaContextMessage(cudaContext);
        if (context == 0)
        {
            throw new InvalidOperationException("GStreamer could not share the recording CUDA context.");
        }

        try
        {
            GstNative.SetContext(element, context);
        }
        finally
        {
            GstNative.UnrefMiniObject(context);
        }
    }

    /// <inheritdoc />
    public void RefSink(nint element) => _ = GstNative.RefSink(element);

    /// <inheritdoc />
    public bool QueryCudaContext(nint element, out nint cudaContext)
    {
        cudaContext = 0;
        nint query = GstNative.NewContextQuery(CudaContextType);
        if (query == 0)
        {
            throw new InvalidOperationException("GStreamer could not allocate a CUDA context query.");
        }

        try
        {
            if (GstNative.QueryElement(element, query) == 0)
            {
                return false;
            }

            GstNative.ParseContextQuery(query, out nint context);
            nint structure = context == 0 ? 0 : GstNative.ContextStructure(context);
            nint value = structure == 0 ? 0 : GstNative.StructureValue(structure, CudaContextType);
            cudaContext = value == 0 ? 0 : GObjectNative.GetObject(value);
            return true;
        }
        finally
        {
            GstNative.UnrefMiniObject(query);
        }
    }

    /// <summary>Initializes the packaged media runtime under a published directory and creates the adapter on it.</summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    /// <returns>The adapter, as its interface.</returns>
    internal static IGstMedia Create(string baseDirectory)
    {
        GstRuntime.Initialize(baseDirectory);
        return new GstMedia();
    }

    private static string ReadName(nint feature)
    {
        nint name = GstNative.GetObjectName(feature);
        try
        {
            return Marshal.PtrToStringUTF8(name) ?? throw new InvalidOperationException("GStreamer returned an unnamed encoder factory.");
        }
        finally
        {
            GstNative.Free(name);
        }
    }
}
