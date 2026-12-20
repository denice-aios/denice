// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The <see cref="IThreadWait"/> of every OS: a timed wait on the signal, which blocks the calling thread in the kernel until
/// the signal is set or the interval runs out. Made only in the assembly's Register method.
/// </summary>
internal sealed class KernelThreadWait : IThreadWait
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KernelThreadWait"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal KernelThreadWait()
    {
    }

    /// <inheritdoc />
    public void Wait(ManualResetEventSlim wake, TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(wake);
        _ = wake.Wait(interval);
    }
}
