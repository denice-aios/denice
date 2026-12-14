// Copyright (c) Denice.ai. All rights reserved.

using SharpGen.Runtime;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A SharpGen callback for the native release keeper's tests: it tells whether it has been disposed, and can fail its
/// disposal.
/// </summary>
/// <param name="failsDisposal">Whether disposing it throws an <see cref="InvalidOperationException"/>.</param>
internal sealed class KeptCallback(bool failsDisposal = false) : CallbackBase
{
    /// <summary>Gets a value indicating whether the callback has been disposed.</summary>
    internal bool WasDisposed => IsDisposed;

    /// <inheritdoc />
    protected override void DisposeCore(bool disposing)
    {
        base.DisposeCore(disposing);
        if (failsDisposal && disposing)
        {
            throw new InvalidOperationException("The callback's disposal failed.");
        }
    }
}
