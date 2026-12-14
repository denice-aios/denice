// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The wave-out redirection's own bookkeeping, between the owner's replacements (<see cref="WaveOutHooks"/>) and the
/// pointer-free <see cref="IWaveOutTarget"/>: the target, and each wave-out handle Chromium holds with its
/// <see cref="WaveOutStream"/> and its borrowed completion event. DENICE numbers the handles itself, since a wave-out
/// handle is opaque to its caller.
/// </summary>
/// <param name="target">What answers the redirected calls.</param>
internal sealed class WaveOutStreams(IWaveOutTarget target)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<nint, (WaveOutStream Stream, BorrowedEvent? Done)> _open = [];
    private long _lastHandle;

    /// <summary>Gets what answers the redirected calls.</summary>
    internal IWaveOutTarget Target { get; } = target;

    /// <summary>Makes the handle for one open.</summary>
    /// <returns>The handle, numbered after every earlier one.</returns>
    internal WaveOutStream Next() => new((nint)Interlocked.Increment(ref _lastHandle));

    /// <summary>Keeps an opened handle and its completion event.</summary>
    /// <param name="stream">The handle.</param>
    /// <param name="done">Its borrowed completion event, owned here from now on, or <see langword="null"/>.</param>
    internal void Add(WaveOutStream stream, BorrowedEvent? done)
    {
        lock (_gate)
        {
            _open[stream.Value] = (stream, done);
        }
    }

    /// <summary>Finds an open handle.</summary>
    /// <param name="handle">The number Chromium passed.</param>
    /// <param name="stream">The handle, when open.</param>
    /// <param name="done">Its completion event, when it has one.</param>
    /// <returns>Whether the handle is open.</returns>
    internal bool TryFind(nint handle, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WaveOutStream? stream, out BorrowedEvent? done)
    {
        lock (_gate)
        {
            bool found = _open.TryGetValue(handle, out (WaveOutStream Stream, BorrowedEvent? Done) open);
            stream = open.Stream;
            done = open.Done;
            return found;
        }
    }

    /// <summary>Forgets a closed handle and releases its completion event.</summary>
    /// <param name="handle">The number Chromium passed.</param>
    /// <param name="stream">The handle, when it was open.</param>
    /// <returns>Whether the handle was open.</returns>
    internal bool TryRemove(nint handle, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WaveOutStream? stream)
    {
        (WaveOutStream Stream, BorrowedEvent? Done) open;
        bool found;
        lock (_gate)
        {
            found = _open.Remove(handle, out open);
        }

        open.Done?.Dispose();
        stream = open.Stream;
        return found;
    }
}
