// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An event query with no GPU: each poll returns the next scripted HRESULT and then keeps returning the last one (zero,
/// done, when nothing is scripted), after running <see cref="OnPoll"/>, which a test uses to move a fake clock. Its GPU
/// (<see cref="FakeGraphicsAdapters"/>) answers the fence service for its <see cref="State"/>.
/// </summary>
internal sealed class FakeGpuFence
{
    private readonly Queue<int> _results = new();

    /// <summary>Gets the state the fence service hands out for this fence.</summary>
    internal Handle State { get; } = new EventQuery(new GpuFenceState(null!, null!));

    /// <summary>Gets or sets the action run at each poll, before its result is returned.</summary>
    internal Action? OnPoll { get; set; }

    /// <summary>Gets the number of signals.</summary>
    internal int Signals { get; private set; }

    /// <summary>Gets the number of polls.</summary>
    internal int Polls { get; private set; }

    /// <summary>Gets a value indicating whether the fence was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Signals the fence.</summary>
    internal void Signal() => Signals++;

    /// <summary>Polls the fence.</summary>
    /// <returns>The next scripted HRESULT.</returns>
    internal int Poll()
    {
        Polls++;
        OnPoll?.Invoke();
        return _results.Count switch
        {
            0 => 0,
            1 => _results.Peek(),
            _ => _results.Dequeue(),
        };
    }

    /// <summary>Releases the fence.</summary>
    internal void Release() => IsDisposed = true;

    /// <summary>Scripts the poll results in order; the last repeats.</summary>
    /// <param name="results">The HRESULTs.</param>
    internal void Returns(params int[] results)
    {
        foreach (int result in results)
        {
            _results.Enqueue(result);
        }
    }
}
