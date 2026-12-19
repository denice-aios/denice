// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Runtime;

/// <summary>
/// Registers every production service: the engine's (and through it every assembly under it), the settings', Updates', and
/// this assembly's own.
/// <see cref="Program"/>'s entry point starts the lookup with it, and a test process starts production for its tests with
/// it, so a test that falls through gets exactly what the app would.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers every production service.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Engine.Registration.Register(r);
        Scripting.Registration.Register(r);
        Settings.Registration.Register(r);
        Updates.Registration.Register(r);
        r.Shared<RunRecording>(_ => new RunRecording());
        r.Shared<IRunRecorder>(l => l.Get<RunRecording>());
    }
}
