// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Ownership;
using Denice.Composition;
using SharpGen.Runtime;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// Keeps SharpGen callbacks that native code may still hold until it lets go, then disposes them. A
/// <see cref="CallbackBase"/> starts with one reference, Denice's own; native code adds its own and holds the managed object
/// only through a weak handle, and nothing tells the managed side when native code releases it. So the keeper holds each
/// callback strongly, and one timer on the lookup's clock checks every kept callback each 100 ms: it adds a reference and
/// releases it, and a count of one left means only Denice's reference remains, so it disposes the callback. A failed check
/// or disposal is reported through <see cref="INativeReleaseFailures"/>. At shutdown it disposes what is released and
/// reports each callback native code still holds; those stay kept, and the timer goes on until each is released and
/// disposed. Made only in this assembly's <see cref="Registration.Register"/>; the layer that owns it disposes it.
/// </summary>
internal sealed class NativeReleaseKeeper : IDisposable
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(100);

    private readonly Lock _gate = new();
    private readonly List<CallbackBase> _kept = [];
    private ITimer? _timer;
    private bool _shutDown;

    /// <summary>Initializes a new instance of the <see cref="NativeReleaseKeeper"/> class.</summary>
    internal NativeReleaseKeeper()
    {
    }

    /// <summary>Disposes each kept callback native code has let go of, and reports each one it still holds.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_shutDown)
            {
                return;
            }

            _shutDown = true;
            DisposeReleasedLocked();
            foreach (CallbackBase held in _kept)
            {
                ServiceLookup.Get<INativeReleaseFailures>().StillHeldAtShutdown(Describe(held));
            }

            StopWhenDone();
        }
    }

    /// <summary>Takes a callback over: the keeper holds it and disposes it once native code has let go of it.</summary>
    /// <param name="callback">The callback, with Denice's own reference, which the keeper now owns.</param>
    internal void Keep([Owned] CallbackBase callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_gate)
        {
            _kept.Add(callback);
            _timer ??= ServiceLookup.Get<TimeProvider>().CreateTimer(_ => DisposeReleased(), null, Period, Period);
        }
    }

    private static string Describe(CallbackBase callback) => callback.GetType().Name;

    /// <summary>
    /// Returns whether only Denice's own reference is left: a reference added first keeps the count from reaching zero
    /// while it is read.
    /// </summary>
    private static bool IsReleased(CallbackBase callback)
    {
        _ = callback.AddRef();
        return callback.Release() == 1;
    }

    private void DisposeReleased()
    {
        lock (_gate)
        {
            DisposeReleasedLocked();
            StopWhenDone();
        }
    }

    private void DisposeReleasedLocked()
    {
        for (int index = _kept.Count - 1; index >= 0; index--)
        {
            CallbackBase callback = _kept[index];
            try
            {
                if (IsReleased(callback))
                {
                    _kept.RemoveAt(index);
                    callback.Dispose();
                }
            }
            catch (Exception failure) when (ServiceLookup.Get<INativeReleaseFailures>().CheckFailed(Describe(callback), failure))
            {
                // Recorded through the failures; a callback still kept is checked again on the next tick.
            }
        }
    }

    private void StopWhenDone()
    {
        if (_shutDown && _kept.Count == 0)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
