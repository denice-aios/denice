// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Registers the one settings manager under its read and management interfaces: the second registration hands out the
/// same object, so there is one manager. Its declarations and providers are its own and are never registered.
/// Runtime.Registration.Register calls it.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<ISettings>(_ => new SettingsManager());
        r.Shared<ISettingsManager>(lookup => (ISettingsManager)lookup.Get<ISettings>());
    }
}
