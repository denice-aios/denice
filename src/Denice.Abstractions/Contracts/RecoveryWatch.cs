// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A crash's observation of the target it asked to fail, kept for the matching wait (<see cref="IComponentDiagnostics"/>).
/// An operation handle, not a service. Disposing it releases the observation only: it never disposes the target or stops
/// its recovery. Each component's watch implements <see cref="Dispose(bool)"/>, the standard dispose pattern.
/// </summary>
public abstract class RecoveryWatch : IDisposable
{
    /// <summary>Releases the observation.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the observation.</summary>
    /// <param name="disposing">Whether it is being disposed (<see langword="true"/>), not finalized.</param>
    protected abstract void Dispose(bool disposing);
}
