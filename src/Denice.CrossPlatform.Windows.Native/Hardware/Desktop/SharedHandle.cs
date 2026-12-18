// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owner of closing a shared NT handle (<see cref="ISharedHandle"/>): the runtime's owning handle wrapper closes it
/// (<c>CloseHandle</c>), so this assembly declares no kernel32 import. Made only in the assembly's Register method and
/// handed out only as its interface.
/// </summary>
internal sealed class SharedHandle : ISharedHandle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SharedHandle"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal SharedHandle()
    {
    }

    /// <inheritdoc />
    public void Close(nint handle)
    {
        using var owned = new SafeWaitHandle(handle, ownsHandle: true);
    }
}
