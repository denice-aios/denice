// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// One successful join of the multithreaded apartment (<see cref="IComApartment.TryJoinMultithreaded"/>): disposing it
/// leaves once, on the thread that joined.
/// </summary>
internal sealed class ComApartmentMembership : IDisposable
{
    private readonly Thread _thread = Thread.CurrentThread;
    private bool _left;

    /// <summary>Initializes a new instance of the <see cref="ComApartmentMembership"/> class, on the joining thread.</summary>
    internal ComApartmentMembership()
    {
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Another thread disposes it.</exception>
    public void Dispose()
    {
        if (_left)
        {
            return;
        }

        RequireThread();
        _left = true;
        ServiceLookup.Get<IComRuntime>().Uninitialize();
    }

    private void RequireThread()
    {
        if (_thread != Thread.CurrentThread)
        {
            throw new InvalidOperationException("A COM apartment must be left on the thread that joined it.");
        }
    }
}
