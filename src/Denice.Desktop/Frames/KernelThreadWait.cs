// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The <see cref="IThreadWait"/> of every OS: a timed wait on the signal, which blocks the calling thread in the kernel until
/// the signal is set or the interval runs out; a wait with no signal of its caller's waits on one of its own that is never
/// set. Made only in the assembly's Register method.
/// </summary>
internal sealed class KernelThreadWait : IThreadWait, IDisposable
{
    private readonly ManualResetEventSlim _neverSet = new();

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

    /// <inheritdoc />
    public void Wait(TimeSpan interval) => Wait(_neverSet, interval);

    /// <inheritdoc />
    public void Dispose() => _neverSet.Dispose();
}
