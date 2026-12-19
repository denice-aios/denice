// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The <see cref="ICudaCapture"/> task over the packaged media runtime (<see cref="IGstMedia"/>) and the recording's CUDA
/// context (<see cref="LinuxCudaContext"/>), which it hands out as an <see cref="ICudaRecordingContext"/> its caller owns.
/// It makes no native call of its own. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class CudaCapture : ICudaCapture
{
    /// <summary>Initializes a new instance of the <see cref="CudaCapture"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal CudaCapture()
    {
    }

    /// <inheritdoc />
    public ICudaRecordingContext Open(string baseDirectory, int frameCapacity)
    {
        // GStreamer's CUDA binding (gst_cuda_load_library) needs the runtime loaded first.
        ServiceLookup.Get<IGstMedia>().Initialize(baseDirectory);
        return LinuxCudaContext.Create(frameCapacity);
    }

    /// <inheritdoc />
    public Handle CopyTexture(ICudaRecordingContext capture, uint texture, int width, int height, long slot) =>
        MadeHere.As<LinuxCudaContext>(capture, nameof(capture)).CopyTexture(texture, width, height, slot).Handle;

    /// <inheritdoc />
    public bool IsCopied(Handle frame)
    {
        LinuxCudaContext.DeviceFrame copied = Frame(frame);
        return copied.Owner.IsCopied(copied);
    }

    /// <inheritdoc />
    public void ReleaseFrame(Handle frame) => Frame(frame).Dispose();

    private static LinuxCudaContext.DeviceFrame Frame(Handle frame) => OwnHandles.Value<CudaRecordingFrame, LinuxCudaContext.DeviceFrame>(frame);
}
