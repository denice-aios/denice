// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The packaged GStreamer runtime the recorder builds its MP4 pipeline on: elements created only from their packaged
/// plugins, checked property writes, links and states, the bus, appsrc buffers, and hardware-encoder discovery. It is the
/// only way the recorder reaches GStreamer or GObject. Each member is one native step that reports its native outcome; the
/// recorder owns every decision (pipeline shape, encoder selection, backpressure, frame timestamps, the end-of-stream and
/// state waits, error latching and wording), so that logic runs against a fake on any machine.
/// </summary>
internal interface IGstMedia
{
    /// <summary>
    /// Loads the packaged media libraries under a published directory and discovers their plugins, once per process;
    /// later calls return at once. Every other member needs it first.
    /// </summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    void Initialize(string baseDirectory);

    /// <summary>Creates a pipeline.</summary>
    /// <param name="name">The pipeline name.</param>
    /// <returns>The owned pipeline, or zero.</returns>
    nint NewPipeline(string name);

    /// <summary>Gets a pipeline's bus.</summary>
    /// <param name="pipeline">The pipeline.</param>
    /// <returns>The owned bus, or zero.</returns>
    nint Bus(nint pipeline);

    /// <summary>Adds an element to a pipeline, which takes its floating reference.</summary>
    /// <param name="pipeline">The pipeline.</param>
    /// <param name="element">The element.</param>
    /// <returns>Whether the pipeline took the element.</returns>
    bool AddToPipeline(nint pipeline, nint element);

    /// <summary>
    /// Creates an element only from its expected packaged plugin; throws <see cref="NotSupportedException"/> when the
    /// packaged runtime has no usable factory there.
    /// </summary>
    /// <param name="factory">The element factory.</param>
    /// <param name="plugin">The expected plugin basename.</param>
    /// <param name="name">The instance name.</param>
    /// <returns>The owned floating element.</returns>
    nint CreateElement(string factory, string plugin, string name);

    /// <summary>Links two elements.</summary>
    /// <param name="source">The upstream element.</param>
    /// <param name="destination">The downstream element.</param>
    /// <returns>Whether they linked.</returns>
    bool Link(nint source, nint destination);

    /// <summary>
    /// Configures an appsrc as a live, non-blocking, externally timestamped source of the given caps with a buffer limit.
    /// </summary>
    /// <param name="source">The appsrc.</param>
    /// <param name="caps">The caps description.</param>
    /// <param name="maximumBuffers">The queued-buffer limit; zero for none.</param>
    /// <returns>Whether GStreamer could parse the caps.</returns>
    bool ConfigureLiveSource(nint source, string caps, ulong maximumBuffers);

    /// <summary>Sets an integer property and checks its type, range and applied value.</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The property.</param>
    /// <param name="value">The value.</param>
    void SetInt(nint element, string name, int value);

    /// <summary>
    /// Sets an integer file-descriptor property (fdsink's <c>fd</c>) from the owning handle and checks its type, range and
    /// applied value. The handle is passed through the generated marshaller, which keeps it alive for the call; the caller
    /// keeps it open until the element no longer writes through it.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The property.</param>
    /// <param name="file">The open file whose descriptor the element writes through.</param>
    void SetFileDescriptor(nint element, string name, SafeFileHandle file);

    /// <summary>Sets an unsigned integer property and checks its type, range and applied value.</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The property.</param>
    /// <param name="value">The value.</param>
    void SetUInt(nint element, string name, uint value);

    /// <summary>Sets a boolean property and checks its type and applied value.</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The property.</param>
    /// <param name="value">The value.</param>
    void SetBoolean(nint element, string name, bool value);

    /// <summary>Reads a readable unsigned property, optionally rejecting a writable one.</summary>
    /// <param name="instance">The object.</param>
    /// <param name="name">The property.</param>
    /// <param name="requireReadOnly">Whether a writable property counts as absent.</param>
    /// <returns>The value, or <see langword="null"/> for an absent or incompatible property.</returns>
    uint? ReadUInt(nint instance, string name, bool requireReadOnly);

    /// <summary>Requests a state change.</summary>
    /// <param name="element">The element.</param>
    /// <param name="state">The GstState.</param>
    /// <returns>Whether the request was not rejected outright.</returns>
    bool SetState(nint element, int state);

    /// <summary>Waits for a state change to complete.</summary>
    /// <param name="element">The element.</param>
    /// <param name="current">The current GstState.</param>
    /// <param name="timeoutNanoseconds">The longest wait.</param>
    /// <returns>The GstStateChangeReturn.</returns>
    int GetState(nint element, out int current, ulong timeoutNanoseconds);

    /// <summary>Reads an appsrc's queued buffer count.</summary>
    /// <param name="source">The appsrc.</param>
    /// <returns>The count.</returns>
    ulong QueuedBuffers(nint source);

    /// <summary>
    /// Wraps a device frame as GStreamer CUDA memory in a timestamped buffer and pushes it. On success of the wrapping the
    /// frame belongs to GStreamer until its final memory reference releases it; throws when no buffer or wrapper could be
    /// made, with the frame's native ownership cancelled.
    /// </summary>
    /// <param name="source">The appsrc.</param>
    /// <param name="frame">The device frame.</param>
    /// <param name="cuda">The CUDA owner, which wraps the frame (libgstcuda).</param>
    /// <param name="timestamp">The presentation time in nanoseconds.</param>
    /// <param name="duration">The duration in nanoseconds.</param>
    /// <returns>The GstFlowReturn of the push.</returns>
    int PushCudaFrame(nint source, CudaFrame frame, ICudaDriver cuda, ulong timestamp, ulong duration);

    /// <summary>
    /// Copies interleaved samples into a new timestamped buffer and pushes it; throws <see cref="IOException"/> when no
    /// buffer could be allocated or filled.
    /// </summary>
    /// <param name="source">The appsrc.</param>
    /// <param name="interleaved">The samples.</param>
    /// <param name="bytes">The bytes to copy from the start of the samples.</param>
    /// <param name="timestamp">The presentation time in nanoseconds.</param>
    /// <param name="duration">The duration in nanoseconds.</param>
    /// <returns>The GstFlowReturn of the push.</returns>
    int PushSamples(nint source, float[] interleaved, nuint bytes, ulong timestamp, ulong duration);

    /// <summary>Ends an appsrc's stream.</summary>
    /// <param name="source">The appsrc.</param>
    /// <returns>The GstFlowReturn.</returns>
    int EndStream(nint source);

    /// <summary>Pops the next bus message of the given types, waiting up to a timeout.</summary>
    /// <param name="bus">The bus.</param>
    /// <param name="timeoutNanoseconds">The longest wait; zero to poll.</param>
    /// <param name="types">The GstMessageType mask.</param>
    /// <returns>The owned message, or zero.</returns>
    nint PopMessage(nint bus, ulong timeoutNanoseconds, uint types);

    /// <summary>Reads a message's GstMessageType.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The type.</returns>
    uint MessageType(nint message);

    /// <summary>Reads an error message's GError text.</summary>
    /// <param name="message">The error message.</param>
    /// <returns>The text, or <see langword="null"/> when GStreamer supplied none.</returns>
    string? ErrorText(nint message);

    /// <summary>Releases a message.</summary>
    /// <param name="message">The message.</param>
    void ReleaseMessage(nint message);

    /// <summary>Releases an object reference (element, bus or pipeline).</summary>
    /// <param name="instance">The object.</param>
    void Release(nint instance);

    /// <summary>Lists the packaged nvcodec element factories that accept the input caps and produce H.264.</summary>
    /// <param name="inputCaps">The input caps description.</param>
    /// <returns>The factory names, in registry order.</returns>
    IReadOnlyList<string> H264Factories(string inputCaps);

    /// <summary>Supplies a GstCudaContext to an element as its gst.cuda.context.</summary>
    /// <param name="element">The element.</param>
    /// <param name="cudaContext">The GstCudaContext.</param>
    /// <param name="cuda">The CUDA owner, which creates the GstContext (libgstcuda).</param>
    void ShareCudaContext(nint element, nint cudaContext, ICudaDriver cuda);

    /// <summary>Takes a full reference to a floating element.</summary>
    /// <param name="element">The element.</param>
    void RefSink(nint element);

    /// <summary>Queries an element's active gst.cuda.context.</summary>
    /// <param name="element">The element.</param>
    /// <param name="cudaContext">The GstCudaContext it answered, or zero when its answer carried none.</param>
    /// <returns>Whether the element answered the query.</returns>
    bool QueryCudaContext(nint element, out nint cudaContext);
}
