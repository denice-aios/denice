// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>A Media Foundation session with no COM or Media Foundation runtime: it records only that it was closed.</summary>
internal sealed class FakeMediaSession : IDisposable
{
    /// <summary>Gets a value indicating whether the session was closed.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;
}
