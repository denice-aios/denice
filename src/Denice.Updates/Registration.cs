// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Updates;

/// <summary>
/// Registers Updates' settings (<see cref="UpdateSettings"/>) and the listener that restarts the update loop's wait when
/// they change. Runtime.Registration.Register calls it.
/// </summary>
internal static class Registration
{
    /// <summary>Registers this assembly's settings and services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Add<Setting>(UpdateSettings.Enabled);
        r.Add<Setting>(UpdateSettings.Channel);
        r.Add<Setting>(UpdateSettings.CheckInterval);
        r.Shared(_ => new UpdateWaits());
        r.Add<ISettingsListener>(new UpdateSettingsListener());
    }
}
