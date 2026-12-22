// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Diagnostics;
using Denice.Engine.Machine;
using Denice.Engine.Messages;

namespace Denice.Engine;

/// <summary>
/// Registers the engine's services and those of the assemblies under it: the boundary adapters, the OS-uniform
/// adapters, and the one per-OS implementation (its <c>PlatformServices.Register</c>, the single Engine reach into a
/// per-OS assembly). It also registers the clock, <see cref="TimeProvider.System"/>, the one place the system clock is
/// read. Its own services are the run control, the run's clock, the one status door, the Diagnostics display, the application server's host, the web server’s Diagnostics (one object under its public and Engine-only interfaces), and the makers of
/// the per-run objects: the startup timeline, the application session, a server attempt, a WebSocket connection, and the
/// screen channel's endpoint.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services and those of the assemblies under it.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Boundaries.Registration.Register(r);
        CrossPlatform.Registration.Register(r);
        global::Denice.CrossPlatform.PlatformServices.Register(r);
        r.Shared<TimeProvider>(_ => TimeProvider.System);
        r.Shared<IMachineFacts>(_ => new MachineFacts());
        r.Shared<IRunControl>(_ => new RunControl());
        r.Shared<RunClock>(_ => new RunClock());
        r.Shared<IRunClock>(l => l.Get<RunClock>());
        r.Shared<PartStatus>(_ => new PartStatus());
        r.Shared<IStatus>(l => l.Get<PartStatus>());

        // A run's output lines count from its start's zero, as its startup lines do.
        r.Shared<StartupTimelineMaker>(_ => (zero, write, thumped) =>
        {
            ServiceLookup.Get<RunClock>().CountFrom(zero);
            return new StartupTimeline(zero, write, () => { }, thumped);
        });
        r.Shared<ApplicationSessionMaker>(_ => (ready, note) => new ApplicationSupervisor(ready, note));
        r.Shared<IApplicationHost>(_ => new ApplicationServer.Host());
        r.Shared<RunningApplicationMaker>(_ => application => new ApplicationServer(application));
        r.Shared<ApplicationDiagnostics>(_ => new ApplicationDiagnostics());
        r.Shared<IApplicationDiagnostics>(l => l.Get<ApplicationDiagnostics>());
        r.Shared<IApplicationDiagnosticsOwner>(l => l.Get<ApplicationDiagnostics>());
        r.Shared<ApplicationConnectionMaker>(_ => socket => new WebSocketApplicationConnection(socket));
        r.Shared<DiagnosticsDisplay>(_ => new DiagnosticsDisplay());
        r.Shared<IDiagnosticsDisplay>(l => l.Get<DiagnosticsDisplay>());
    }
}
