// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine;

/// <summary>
/// The reporting side of the web server's Diagnostics (<see cref="ApplicationDiagnostics"/>), Engine-only: the supervisor
/// hands it each ready attempt's host to observe, and keeps owning and disposing that host.
/// </summary>
internal interface IApplicationDiagnosticsOwner
{
    /// <summary>
    /// Observes a ready attempt: its host's loss and its application page's readiness. Disposing the handle detaches the
    /// observation and clears the borrowed host; it never disposes the host.
    /// </summary>
    /// <param name="host">The attempt's running host, which the supervisor owns.</param>
    /// <param name="pageRevision">The application-page revision the supervisor published for the attempt.</param>
    /// <returns>The handle, kept until the attempt ends.</returns>
    IDisposable Observe(IRunningApplication host, long pageRevision);
}
