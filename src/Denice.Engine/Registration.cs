// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Machine;

namespace Denice.Engine;

/// <summary>
/// Registers the engine's services and those of the assemblies under it: the boundary adapters, the OS-uniform
/// adapters, and the one per-OS implementation (its <c>PlatformServices.Register</c>, the single Engine reach into a
/// per-OS assembly). It also registers the clock, <see cref="TimeProvider.System"/>, the one place the system clock is
/// read.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services and those of the assemblies under it.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Boundaries.Registration.Register(r);
        CrossPlatform.Registration.Register(r);
        global::Denice.CrossPlatform.PlatformServices.Register(r);
        r.Shared<TimeProvider>(_ => TimeProvider.System);
        r.Shared<IMachineFacts>(_ => new MachineFacts());
    }
}
