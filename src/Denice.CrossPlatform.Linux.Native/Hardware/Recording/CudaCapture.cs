// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The <see cref="ICudaCapture"/> task over the packaged media runtime (<see cref="IGstMedia"/>) and the recording's CUDA
/// context (<see cref="LinuxCudaContext"/>). It makes no native call of its own. Made only in
/// <see cref="Registration.Register"/>.
/// </summary>
internal sealed class CudaCapture : ICudaCapture
{
    /// <summary>Initializes a new instance of the <see cref="CudaCapture"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal CudaCapture()
    {
    }

    /// <inheritdoc />
    public Handle Open(string baseDirectory, int frameCapacity)
    {
        // GStreamer's CUDA binding (gst_cuda_load_library) needs the runtime loaded first.
        ServiceLookup.Get<IGstMedia>().Initialize(baseDirectory);
        return new CudaRecordingContext(LinuxCudaContext.Create(frameCapacity));
    }

    /// <inheritdoc />
    public Handle CopyTexture(Handle capture, uint texture, int width, int height, long slot) =>
        Context(capture).CopyTexture(texture, width, height, slot).Handle;

    /// <inheritdoc />
    public bool IsCopied(Handle frame)
    {
        LinuxCudaContext.DeviceFrame copied = Frame(frame);
        return copied.Owner.IsCopied(copied);
    }

    /// <inheritdoc />
    public void ReleaseFrame(Handle frame) => Frame(frame).Dispose();

    /// <inheritdoc />
    public int OutstandingFrames(Handle capture) => Context(capture).OutstandingFrames;

    /// <inheritdoc />
    public string DescribeHeldFrames(Handle capture) => Context(capture).HeldFrames;

    /// <inheritdoc />
    public void Close(Handle capture) => Context(capture).Close();

    private static LinuxCudaContext Context(Handle capture) => OwnHandles.Value<CudaRecordingContext, LinuxCudaContext>(capture);

    private static LinuxCudaContext.DeviceFrame Frame(Handle frame) => OwnHandles.Value<CudaRecordingFrame, LinuxCudaContext.DeviceFrame>(frame);
}
