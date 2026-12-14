// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A shared fence reference with no GPU: a signal completes at once, so every reference to the same fence (the one a device
/// created and each one opened through its handle) reads the highest value signalled. Its GPU
/// (<see cref="FakeGraphicsAdapters"/>) answers the shared fence service for its <see cref="State"/>.
/// </summary>
internal sealed class FakeGpuSharedFence
{
    private readonly FakeGpuSharedFence? _created;
    private ulong _value;

    /// <summary>Initializes a new instance of the <see cref="FakeGpuSharedFence"/> class.</summary>
    /// <param name="created">The fence a device created, when this reference was opened through its handle.</param>
    internal FakeGpuSharedFence(FakeGpuSharedFence? created = null)
    {
        _created = created;
    }

    /// <summary>Gets the state the shared fence service hands out for this reference.</summary>
    internal Handle State { get; } = new SharedFence(new GpuSharedFenceState(null!, null!));

    /// <summary>Gets the values signalled through this reference, in order.</summary>
    internal List<ulong> Signals { get; } = [];

    /// <summary>Gets the value every reference to the fence reads.</summary>
    internal ulong CompletedValue => _created?.CompletedValue ?? _value;

    /// <summary>Gets a value indicating whether the reference was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Signals a value, which completes at once.</summary>
    /// <param name="value">The value.</param>
    internal void Signal(ulong value)
    {
        Signals.Add(value);
        if (_created is null)
        {
            _value = value;
        }
        else
        {
            _created.Signal(value);
        }
    }

    /// <summary>Releases the reference.</summary>
    internal void Release() => IsDisposed = true;
}
