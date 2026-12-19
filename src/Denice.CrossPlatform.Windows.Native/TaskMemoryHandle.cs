// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// COM task memory DENICE owns for as long as an object that native code holds is alive: the redirected audio client's
/// buffer, which Chromium writes into until its last release. Disposing it, or critical finalization once its holder is
/// collected, frees the memory through <see cref="ComRuntime"/>, the owner of the COM task allocator. Only memory from
/// <see cref="IComRuntime.CopyToTaskMemory"/> is owned this way.
/// </summary>
internal sealed class TaskMemoryHandle : SafeHandle
{
    private TaskMemoryHandle(nint memory)
        : base(0, ownsHandle: true) => SetHandle(memory);

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Gets the memory's address, valid while this handle is alive and not disposed.</summary>
    internal nint Address => handle;

    /// <summary>Takes ownership of memory from the COM task allocator.</summary>
    /// <param name="memory">The memory, from <see cref="IComRuntime.CopyToTaskMemory"/>.</param>
    /// <returns>The owning handle.</returns>
    internal static TaskMemoryHandle Own(nint memory) => new(memory);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        ComRuntime.FreeOwnedTaskMemory(handle);
        return true;
    }
}
