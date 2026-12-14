// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A CUDA driver with no GPU: every call is recorded by name, returns success unless the test scripts a status, keeps a
/// real context stack, and tracks the device allocations still live, so the recorder's CUDA logic runs on any machine.
/// </summary>
internal sealed class FakeCudaDriver : ICudaDriver
{
    /// <summary>The GstCudaContext the fake creates.</summary>
    internal const nint ContextObject = 0x7000;

    /// <summary>The CUcontext of <see cref="ContextObject"/>.</summary>
    internal const nint ContextHandle = 0x7100;

    private readonly Stack<Handle> _stack = new();
    private ulong _nextDevice = 0xD000;

    /// <summary>Gets every call in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the CUDA status each named call returns (zero when absent).</summary>
    internal Dictionary<string, int> Statuses { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the live device allocations.</summary>
    internal HashSet<ulong> Live { get; } = [];

    /// <summary>Gets or sets the GL device count reported.</summary>
    internal uint DeviceCount { get; set; } = 1;

    /// <summary>Gets or sets a value indicating whether GStreamer's CUDA binding loads.</summary>
    internal bool GstCudaLoads { get; set; } = true;

    /// <summary>Gets or sets the context NewContext returns.</summary>
    internal nint NewContextResult { get; set; } = ContextObject;

    /// <summary>Gets or sets a value indicating whether Pop returns a context other than the one pushed.</summary>
    internal bool PopReturnsAnotherContext { get; set; }

    /// <summary>Gets the number of GstCudaContext references released.</summary>
    internal int ContextsReleased { get; private set; }

    /// <summary>Gets the current context-stack depth.</summary>
    internal int StackDepth => _stack.Count;

    /// <inheritdoc />
    public int Initialize() => Status(nameof(Initialize));

    /// <inheritdoc />
    public CudaGlDevices GetGlDevices() => new(Status(nameof(GetGlDevices)), DeviceCount, 0);

    /// <inheritdoc />
    public bool LoadGstCuda()
    {
        Calls.Add(nameof(LoadGstCuda));
        return GstCudaLoads;
    }

    /// <inheritdoc />
    public nint NewContext(uint device)
    {
        Calls.Add(nameof(NewContext));
        return NewContextResult;
    }

    /// <inheritdoc />
    public bool Push(nint context)
    {
        Calls.Add(nameof(Push));
        _stack.Push(Handle(context));
        return true;
    }

    /// <inheritdoc />
    public Handle? Pop()
    {
        Calls.Add(nameof(Pop));
        Handle? popped = _stack.Count == 0 ? null : _stack.Pop();
        return PopReturnsAnotherContext ? new CudaDriverContext(0x7999) : popped;
    }

    /// <inheritdoc />
    public Handle Handle(nint context) => new CudaDriverContext(context == ContextObject ? ContextHandle : 0);

    /// <inheritdoc />
    public void Release(nint context)
    {
        Calls.Add(nameof(Release));
        ContextsReleased++;
    }

    /// <inheritdoc />
    public nint NewContextMessage(nint context)
    {
        Calls.Add(nameof(NewContextMessage));
        return 0x7200;
    }

    /// <inheritdoc />
    public nint WrapFrame(CudaFrame frame, nint videoInfo)
    {
        Calls.Add(nameof(WrapFrame));
        frame.BeginNativeOwnership();
        return 0x7300;
    }

    /// <inheritdoc />
    public int RegisterImage(out Handle? resource, uint texture)
    {
        resource = new CudaGraphicsResource(0x8000 + (nint)texture);
        return Status(nameof(RegisterImage));
    }

    /// <inheritdoc />
    public int Map(Handle resource, Handle? stream) => Status(nameof(Map));

    /// <inheritdoc />
    public int MappedArray(out Handle? array, Handle resource)
    {
        array = new CudaArray(0x9000);
        return Status(nameof(MappedArray));
    }

    /// <inheritdoc />
    public int Allocate(out ulong device, nuint bytes)
    {
        int status = Status(nameof(Allocate));
        device = status == 0 ? _nextDevice++ : 0;
        if (status == 0)
        {
            _ = Live.Add(device);
        }

        return status;
    }

    /// <inheritdoc />
    public int CopyArrayToDevice(Handle array, ulong device, nuint pitch, nuint height) => Status(nameof(CopyArrayToDevice));

    /// <inheritdoc />
    public int Unmap(Handle resource, Handle? stream) => Status(nameof(Unmap));

    /// <inheritdoc />
    public int CopyArrayToDeviceAsync(Handle array, ulong device, nuint pitch, nuint height, Handle stream) => Status(nameof(CopyArrayToDeviceAsync));

    /// <inheritdoc />
    public int CopyDeviceToHost(byte[] host, ulong device) => Status(nameof(CopyDeviceToHost));

    /// <inheritdoc />
    public int CreateStream(out Handle? stream)
    {
        stream = new CudaStream(0x7400);
        return Status(nameof(CreateStream));
    }

    /// <inheritdoc />
    public int DestroyStream(Handle stream) => Status(nameof(DestroyStream));

    /// <inheritdoc />
    public int CreateEvent(out Handle? cudaEvent)
    {
        cudaEvent = new CudaEvent(0x7500);
        return Status(nameof(CreateEvent));
    }

    /// <inheritdoc />
    public int RecordEvent(Handle cudaEvent, Handle stream) => Status(nameof(RecordEvent));

    /// <inheritdoc />
    public int QueryEvent(Handle cudaEvent) => Status(nameof(QueryEvent));

    /// <inheritdoc />
    public int DestroyEvent(Handle cudaEvent) => Status(nameof(DestroyEvent));

    /// <inheritdoc />
    public int Unregister(Handle resource) => Status(nameof(Unregister));

    /// <inheritdoc />
    public int Free(ulong device)
    {
        int status = Status(nameof(Free));
        if (status == 0)
        {
            _ = Live.Remove(device);
        }

        return status;
    }

    /// <inheritdoc />
    public int Synchronize() => Status(nameof(Synchronize));

    private int Status(string name)
    {
        Calls.Add(name);
        return Statuses.GetValueOrDefault(name);
    }
}
