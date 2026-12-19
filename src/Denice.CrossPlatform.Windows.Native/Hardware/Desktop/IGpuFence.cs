// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The steps on one event query on the device's immediate context: it is signalled after submitted GPU work and polled
/// without flushing. Its owner decides how long to wait and what a failed poll means. It is the behaviour half of a fence:
/// the query is an <see cref="EventQuery"/> handle its owner holds.
/// </summary>
public interface IGpuFence
{
    /// <summary>Ends the query after all work submitted so far and flushes the commands to the GPU.</summary>
    /// <param name="fence">The fence.</param>
    void Signal(Handle fence);

    /// <summary>Polls the query once without flushing.</summary>
    /// <param name="fence">The fence.</param>
    /// <returns>The <c>GetData</c> HRESULT: zero once the work completed, one (<c>S_FALSE</c>) while it is pending, or a failure.</returns>
    int Poll(Handle fence);

    /// <summary>Releases the query.</summary>
    /// <param name="fence">The fence.</param>
    void Release(Handle fence);
}
