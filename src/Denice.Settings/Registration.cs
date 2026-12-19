// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Registers the settings services and the production settings providers (shipped, the settings file, the
/// diagnostics script, the command line). This is the one place the production providers
/// are listed: their order is the order of their lines, the first lowest, and a provider registered later wins. A new
/// provider is one more line, placed where it belongs. Runtime.Registration.Register calls it.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services and providers.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Add<ISettingsProvider>(new ShippedSettingsProvider());
        r.Add<ISettingsProvider>(new SettingsFileProvider());
        r.Add<ISettingsProvider>(new ScriptSettingsProvider());
        r.Add<ISettingsProvider>(new CommandLineSettingsProvider());
        r.Shared<ICommandLineSettings>(_ => new CommandLineValues());
        r.Shared<IScriptSettings>(_ => new ScriptSettingValues());
        r.Shared<ISettingsCatalog>(l => new SettingsCatalog(l.All<ISettingDeclarations>().SelectMany(d => d.Settings).Distinct(ReferenceEqualityComparer.Instance).Cast<Setting>()));
        r.Shared<ISettings>(l => new ProvidedSettings(l.All<ISettingsProvider>()));
        r.Shared<ISettingsChanges>(_ => new SettingsChanges());
    }
}
