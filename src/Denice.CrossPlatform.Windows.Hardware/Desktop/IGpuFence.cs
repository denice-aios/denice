// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// One event query on the device's immediate context: it is signalled after submitted GPU work and polled without
/// flushing. Its owner decides how long to wait and what a failed poll means.
/// </summary>
internal interface IGpuFence : IDisposable
{
    /// <summary>Ends the query after all work submitted so far and flushes the commands to the GPU.</summary>
    void Signal();

    /// <summary>Polls the query once without flushing.</summary>
    /// <returns>The <c>GetData</c> HRESULT: zero once the work completed, one (<c>S_FALSE</c>) while it is pending, or a failure.</returns>
    int Poll();
}
