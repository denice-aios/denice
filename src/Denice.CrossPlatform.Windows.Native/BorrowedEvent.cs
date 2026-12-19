// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Signals an event handle that Chromium owns (IAudioClient::SetEventHandle, waveOutOpen CALLBACK_EVENT) through the
/// managed <see cref="EventWaitHandle"/>; the borrowed handle is never closed by DENICE.
/// </summary>
internal sealed class BorrowedEvent : IDisposable
{
    private BorrowedEvent(nint handle) => Event = Borrow(handle);

    /// <summary>Gets the event, which signals the borrowed handle; valid until this wrapper is disposed.</summary>
    internal EventWaitHandle Event { get; }

    /// <inheritdoc />
    public void Dispose() => Event.Dispose();

    /// <summary>Wraps a borrowed event handle, or returns null for a null handle.</summary>
    /// <param name="handle">The handle Chromium supplied.</param>
    /// <returns>The wrapper, or null.</returns>
    internal static BorrowedEvent? Create(nint handle) => handle == 0 ? null : new BorrowedEvent(handle);

    /// <summary>
    /// Makes an event that signals a borrowed handle. Disposing the event never closes the handle; whoever receives the
    /// event owns it and disposes it.
    /// </summary>
    /// <param name="handle">The handle Chromium supplied; not zero.</param>
    /// <returns>The event.</returns>
    internal static EventWaitHandle Borrow(nint handle)
    {
        var borrowed = new EventWaitHandle(false, EventResetMode.AutoReset);

        // Replace the event's own handle with the borrowed one; ownsHandle false keeps Chromium's handle open.
        borrowed.SafeWaitHandle.Dispose();
        borrowed.SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: false);
        return borrowed;
    }

    /// <summary>Signals the event.</summary>
    internal void Set() => Event.Set();
}
