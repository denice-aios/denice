// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>Owns the allocator callback and releases capacity after each native sample lifetime.</summary>
/// <param name="slots">The capacity semaphore transferred to this callback for disposal.</param>
internal sealed class SampleRelease(SemaphoreSlim slots) : CallbackBase, IMFAsyncCallback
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
    /// An allocator callback returns an HRESULT rather than unwinding across the native ABI. Releasing a slot can fail in
    /// exactly two ways, each reported as <c>E_FAIL</c>: more releases than reservations, or a semaphore already disposed.
    /// </remarks>
    public Result Invoke(IMFAsyncResult asyncResult)
    {
        try
        {
            slots.Release();
            return Result.Ok;
        }
        catch (SemaphoreFullException)
        {
            return Result.Fail;
        }
        catch (ObjectDisposedException)
        {
            return Result.Fail;
        }
    }

    /// <summary>Retains the callback until only its initial managed-owner COM reference remains.</summary>
    /// <returns>The asynchronous completion of callback and semaphore disposal.</returns>
    internal async Task DisposeWhenReleasedAsync()
    {
        // AddRef/Release uses SharpGen's interlocked native reference count.
        // The owner's initial reference prevents a zero-count race while probing.
        // An outstanding Invoke still has the native caller's reference even
        // after it has returned the sample's semaphore slot. The cleanup is scheduled on the lookup's clock.
        while (true)
        {
            _ = AddRef();
            if (Release() == 1)
            {
                Dispose();
                slots.Dispose();
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), ServiceLookup.Get<TimeProvider>()).ConfigureAwait(false);
        }
    }
}
