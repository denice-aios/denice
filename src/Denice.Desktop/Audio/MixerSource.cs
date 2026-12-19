// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// A stream's membership of the registered mixer, once for every OS's stream classes: the stream joins the mixer when
/// its browser stream starts, leaves when it stops, and leaves at the latest in its own Dispose. Joining while joined and
/// leaving while out change nothing.
/// </summary>
public abstract class MixerSource : IMixerSource, IDisposable
{
    private IMixerClaim? _claim;

    /// <summary>Gets a value indicating whether the render thread is inside this source's mix call.</summary>
    public bool InCallback => Volatile.Read(ref _claim)?.InCallback ?? false;

    /// <inheritdoc />
    public abstract void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle);

    /// <summary>Joins the registered mixer: the source is mixed from the next render cycle.</summary>
    public virtual void Join() => Volatile.Write(ref _claim, ServiceLookup.Get<IMixer>().Register(this));

    /// <summary>
    /// Leaves the registered mixer, returning only when the render thread is not inside this source's mix and can never
    /// enter it again (<see cref="IMixer.Unregister"/>), so what the mix reads may be freed once it returns.
    /// </summary>
    public virtual void Leave()
    {
        // The claim is swapped out first, so a join racing this leave is never left in the mixer with no claim.
        if (Interlocked.Exchange(ref _claim, null) is not null)
        {
            ServiceLookup.Get<IMixer>().Unregister(this);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Leaves the mixer; a derived source releases its own resources and calls this.</summary>
    /// <param name="disposing">Whether this is a call from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Leave();
        }
    }
}
