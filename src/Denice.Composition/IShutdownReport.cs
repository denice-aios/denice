// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Hears production end (<see cref="ServiceLookup.Run"/>): once just before production's services are disposed, and once
/// when every one has been, both while production still answers, so it can get the services it reports through.
/// </summary>
public interface IShutdownReport
{
    /// <summary>
    /// Called once the app has ended, returning or throwing, just before production's services are disposed.
    /// </summary>
    void Disposing();

    /// <summary>
    /// Called once every service production built and kept has been disposed, before production forgets them.
    /// </summary>
    /// <param name="exitCode">The app's exit code; 1 when the app threw, whose exception then ends the process.</param>
    /// <param name="disposal">What was disposed, and each Dispose that threw.</param>
    /// <returns>The process's exit code.</returns>
    int Disposed(int exitCode, ServiceDisposal disposal);
}
