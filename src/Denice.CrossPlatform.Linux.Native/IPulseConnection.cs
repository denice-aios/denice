// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// A connection to the PulseAudio-compatible server that <see cref="IPulseClient.Connect"/> opened: a threaded mainloop
/// with a ready context. Whoever holds it owns it: disposing it disconnects the context and stops and frees the mainloop;
/// later calls do nothing. Close its streams first.
/// </summary>
public interface IPulseConnection : IDisposable
{
    /// <summary>Gets a value indicating whether the connection is still open (not yet disposed).</summary>
    bool IsOpen { get; }
}
