// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A GStreamer runtime with no GStreamer: elements are numbered handles remembered by instance name, every step is
/// recorded, links, states, queue depths, bus messages and encoder answers are scripted, and pushed CUDA frames are taken
/// into native ownership exactly as the real wrapper does, so the recorder and encoder-selection logic runs on any machine.
/// </summary>
internal sealed class FakeGstMedia : IGstMedia
{
    private readonly Dictionary<nint, string> _names = [];
    private readonly Queue<(uint Type, string? Error)> _messages = new();
    private nint _next = 0x100;
    private int _held;

    /// <summary>Gets every step in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the H.264 factories the registry lists.</summary>
    internal List<string> Factories { get; } = ["nvh264enc", "nvcudah264enc"];

    /// <summary>Gets the fixed (read-only) CUDA device of each factory's element; absent means writable or none.</summary>
    internal Dictionary<string, uint> FixedDevices { get; } = new(StringComparer.Ordinal) { ["nvcudah264enc"] = 0 };

    /// <summary>Gets or sets the device the input CUDA context reports.</summary>
    internal uint? ContextDevice { get; set; } = 0;

    /// <summary>Gets or sets a value indicating whether the encoder answers its context query.</summary>
    internal bool AnswersContextQuery { get; set; } = true;

    /// <summary>Gets or sets the context the encoder answers, or null for the one it was given.</summary>
    internal nint? AnsweredContext { get; set; }

    /// <summary>Gets the instance names whose links fail.</summary>
    internal HashSet<string> FailingLinks { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the GstStates whose SetState request is rejected.</summary>
    internal HashSet<int> RejectedStates { get; } = [];

    /// <summary>Gets or sets the GstStateChangeReturn of GetState (1, SUCCESS, by default).</summary>
    internal int StateResult { get; set; } = 1;

    /// <summary>Gets or sets the queued buffer count of the video appsrc.</summary>
    internal ulong QueuedVideoBuffers { get; set; }

    /// <summary>Gets or sets the flow the next frame pushes return.</summary>
    internal int FrameFlow { get; set; }

    /// <summary>Gets or sets a value indicating whether the next frame pushes fail before wrapping (no buffer).</summary>
    internal bool FrameBufferFails { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether an element keeps its frames after the pipeline stops, as a leaking
    /// encoder would; by default stopping releases them.
    /// </summary>
    internal bool HoldsFramesAfterStop { get; set; }

    /// <summary>Gets the frames GStreamer took, with their timestamps.</summary>
    internal List<PushedFrame> Frames { get; } = [];

    /// <summary>Gets the timeouts of every bus pop, in nanoseconds.</summary>
    internal List<ulong> PopTimeouts { get; } = [];

    /// <summary>Gets the timeouts of every state wait, in nanoseconds.</summary>
    internal List<ulong> StateTimeouts { get; } = [];

    /// <summary>Gets the element created for each instance name.</summary>
    internal Dictionary<string, nint> Elements { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the elements released.</summary>
    internal List<string> Released { get; } = [];

    /// <summary>Gets or sets a value indicating whether a bus message is delivered only when popped with a timeout.</summary>
    internal bool MessagesOnlyWhenWaiting { get; set; }

    /// <inheritdoc />
    public void Initialize(string baseDirectory) => Calls.Add(nameof(Initialize));

    /// <inheritdoc />
    public nint NewPipeline(string name) => Element("pipeline:" + name);

    /// <inheritdoc />
    public nint Bus(nint pipeline) => Element("bus");

    /// <inheritdoc />
    public bool AddToPipeline(nint pipeline, nint element)
    {
        Calls.Add("Add " + Name(element));
        return true;
    }

    /// <inheritdoc />
    public nint CreateElement(string factory, string plugin, string name)
    {
        Calls.Add($"Create {factory} from {plugin} as {name}");
        nint element = Element(name);
        _names[element] = name + "/" + factory;
        return element;
    }

    /// <inheritdoc />
    public bool Link(nint source, nint destination)
    {
        string link = Name(source) + " > " + Name(destination);
        Calls.Add("Link " + link);
        return !FailingLinks.Contains(Name(source));
    }

    /// <inheritdoc />
    public bool ConfigureLiveSource(nint source, string caps, ulong maximumBuffers)
    {
        Calls.Add($"Configure {Name(source)} {maximumBuffers}: {caps}");
        return true;
    }

    /// <inheritdoc />
    public void SetInt(nint element, string name, int value) => Calls.Add($"Set {Name(element)} {name}");

    /// <inheritdoc />
    public void SetFileDescriptor(nint element, string name, SafeFileHandle file) => Calls.Add($"Set {Name(element)} {name}");

    /// <inheritdoc />
    public void SetUInt(nint element, string name, uint value) => Calls.Add($"Set {Name(element)} {name}={value}");

    /// <inheritdoc />
    public void SetBoolean(nint element, string name, bool value) => Calls.Add($"Set {Name(element)} {name}={value}");

    /// <inheritdoc />
    public uint? ReadUInt(nint instance, string name, bool requireReadOnly)
    {
        if (instance == FakeCudaDriver.ContextObject)
        {
            return ContextDevice;
        }

        string factory = _names[instance].Split('/')[1];
        return requireReadOnly && FixedDevices.TryGetValue(factory, out uint device) ? device : null;
    }

    /// <inheritdoc />
    public bool SetState(nint element, int state)
    {
        Calls.Add("SetState " + state);
        if (state == GstRecordingGraph.NullState && !HoldsFramesAfterStop)
        {
            // Stopping the pipeline drops every buffer it still holds, as GStreamer's flush to NULL does.
            ReleaseHeld();
        }

        return !RejectedStates.Contains(state);
    }

    /// <inheritdoc />
    public int GetState(nint element, out int current, ulong timeoutNanoseconds)
    {
        StateTimeouts.Add(timeoutNanoseconds);
        int requested = int.Parse(Calls.Last(call => call.StartsWith("SetState ", StringComparison.Ordinal))["SetState ".Length..], System.Globalization.CultureInfo.InvariantCulture);
        current = StateResult == 1 ? requested : 0;
        return StateResult;
    }

    /// <inheritdoc />
    public ulong QueuedBuffers(nint source) => string.Equals(Name(source), "compositor-input", StringComparison.Ordinal) ? QueuedVideoBuffers : 0;

    /// <inheritdoc />
    public int PushCudaFrame(nint source, CudaFrame frame, ICudaDriver cuda, ulong timestamp, ulong duration)
    {
        if (FrameBufferFails)
        {
            throw new InvalidOperationException("GStreamer could not allocate a recording buffer.");
        }

        frame.BeginNativeOwnership();
        Frames.Add(new PushedFrame(frame, timestamp, duration));
        return FrameFlow;
    }

    /// <inheritdoc />
    public int PushSamples(nint source, float[] interleaved, nuint bytes, ulong timestamp, ulong duration) => 0;

    /// <inheritdoc />
    public int EndStream(nint source)
    {
        Calls.Add("EndStream " + Name(source));
        return 0;
    }

    /// <inheritdoc />
    public nint PopMessage(nint bus, ulong timeoutNanoseconds, uint types)
    {
        PopTimeouts.Add(timeoutNanoseconds);
        if (_messages.Count == 0 || (MessagesOnlyWhenWaiting && timeoutNanoseconds == 0))
        {
            return 0;
        }

        (uint type, string? error) = _messages.Dequeue();
        nint message = Element("message");
        _names[message] = type + "|" + error;
        return message;
    }

    /// <inheritdoc />
    public uint MessageType(nint message) => uint.Parse(_names[message].Split('|')[0], System.Globalization.CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public string? ErrorText(nint message) => _names[message].Split('|')[1] is { Length: > 0 } text ? text : null;

    /// <inheritdoc />
    public void ReleaseMessage(nint message) => Calls.Add("ReleaseMessage");

    /// <inheritdoc />
    public void Release(nint instance) => Released.Add(Name(instance));

    /// <inheritdoc />
    public IReadOnlyList<string> H264Factories(string inputCaps)
    {
        Calls.Add("Factories " + inputCaps);
        return Factories;
    }

    /// <inheritdoc />
    public void ShareCudaContext(nint element, nint cudaContext, ICudaDriver cuda) => Calls.Add($"Share {cudaContext:X} with {Name(element)}");

    /// <inheritdoc />
    public void RefSink(nint element) => Calls.Add("RefSink " + Name(element));

    /// <inheritdoc />
    public bool QueryCudaContext(nint element, out nint cudaContext)
    {
        cudaContext = AnsweredContext ?? FakeCudaDriver.ContextObject;
        return AnswersContextQuery;
    }

    /// <summary>Queues a bus message.</summary>
    /// <param name="type">The GstMessageType.</param>
    /// <param name="error">The error text of an error message.</param>
    internal void Post(uint type, string? error = null) => _messages.Enqueue((type, error));

    /// <summary>Releases every frame GStreamer still holds, as its final memory unref does.</summary>
    internal void ReleaseFrames()
    {
        ReleaseHeld();
        Frames.Clear();
        _held = 0;
    }

    // Releases the frames pushed since the last release; the pushed frames stay listed with their timestamps.
    private void ReleaseHeld()
    {
        for (; _held < Frames.Count; _held++)
        {
            Frames[_held].Frame.ReleaseNativeOwnership();
        }
    }

    private string Name(nint element) => _names.TryGetValue(element, out string? name) ? name.Split('/')[0] : "?";

    private nint Element(string name)
    {
        nint element = _next++;
        _names[element] = name;
        Elements[name] = element;
        return element;
    }

    /// <summary>One frame GStreamer took, with its timestamps.</summary>
    /// <param name="Frame">The device frame.</param>
    /// <param name="Timestamp">The presentation time in nanoseconds.</param>
    /// <param name="Duration">The duration in nanoseconds.</param>
    internal sealed record PushedFrame(CudaFrame Frame, ulong Timestamp, ulong Duration);
}
