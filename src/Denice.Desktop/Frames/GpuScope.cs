// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// A window's GPU bound to one thread (<see cref="IDesktopWindow.UseGpu"/>): disposing it releases the GPU from that thread,
/// once, so the desktop's other thread can take it next.
/// </summary>
internal sealed class GpuScope : IDisposable
{
    private Action? _release;

    /// <summary>Initializes a new instance of the <see cref="GpuScope"/> class.</summary>
    /// <param name="release">Releases the GPU from the calling thread.</param>
    internal GpuScope(Action release) => _release = release ?? throw new ArgumentNullException(nameof(release));

    /// <inheritdoc />
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
