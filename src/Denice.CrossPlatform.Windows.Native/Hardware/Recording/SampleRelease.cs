// Copyright (c) Denice.ai. All rights reserved.

using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// One NV12 slot's tracked-sample allocator callback (<c>IMFTrackedSample::SetAllocator</c>): Media Foundation invokes it
/// when the sink writer releases a sample written on the slot, and it counts that sample off the slot, so the recorder
/// knows the slot's texture is free again.
/// </summary>
/// <param name="slots">The writer's slots.</param>
/// <param name="slot">The slot this callback counts off.</param>
internal sealed class SampleRelease(VideoSampleSlots slots, int slot) : CallbackBase, IMFAsyncCallback
{
    /// <inheritdoc />
    public Result GetParameters(out AsyncCallbackFlags pdwFlags, out int pdwQueue)
    {
        pdwFlags = AsyncCallbackFlags.None;
        pdwQueue = WorkQueueId.Standard.Id;
        return Result.Ok;
    }

    /// <inheritdoc />
    /// <remarks>
    /// An allocator callback returns an HRESULT rather than unwinding across the native ABI: a release on a slot that holds
    /// no sample is reported as <c>E_FAIL</c>.
    /// </remarks>
    public Result Invoke(IMFAsyncResult asyncResult) => slots.Released(slot) ? Result.Ok : Result.Fail;
}
