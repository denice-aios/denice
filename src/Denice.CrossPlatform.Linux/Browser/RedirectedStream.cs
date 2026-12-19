// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// One Linux stream the mixer pulls (a redirected Chromium playback handle or stream, or a captured speech sink): the
/// <see cref="IMixerSource"/> the registered mixer mixes on its render thread. The stream joins and leaves the mixer
/// itself, and its Dispose leaves it if it is still in.
/// </summary>
internal abstract class RedirectedStream : IMixerSource, IDisposable
{
    private IMixerClaim? _claim;

    /// <inheritdoc />
    public abstract void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle);

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Joins the registered mixer; joining while joined changes nothing.</summary>
    internal void Join() => Volatile.Write(ref _claim, ServiceLookup.Get<IMixer>().Register(this));

    /// <summary>
    /// Leaves the registered mixer, returning only when the render thread is not inside this stream's mix and can never
    /// enter it again (<see cref="IMixer.Unregister"/>); leaving a stream that is not in changes nothing.
    /// </summary>
    internal void Leave()
    {
        if (Interlocked.Exchange(ref _claim, null) is not null)
        {
            ServiceLookup.Get<IMixer>().Unregister(this);
        }
    }

    /// <summary>Leaves the mixer; a derived stream releases its own resources and calls this.</summary>
    /// <param name="disposing">Whether this is a call from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Leave();
        }
    }
}
