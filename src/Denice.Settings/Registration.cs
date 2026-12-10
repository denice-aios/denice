// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Registers the settings services and the production settings providers. This is the one place the production providers
/// are listed: their order is the order of their lines, the first lowest, and a provider registered later wins. A new
/// provider is one more line, placed where it belongs. Runtime.Registration.Register calls it.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services and providers.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        ISettingsProvider commandLine = new CommandLineSettingsProvider();
        r.Add<ISettingsProvider>(new ShippedSettingsProvider());
        r.Add<ISettingsProvider>(new SettingsFileProvider());
        r.Add(commandLine);
        r.Shared(_ => (ICommandLineSettings)commandLine);
        r.Shared<ISettingsCatalog>(l => new SettingsCatalog(l.All<Setting>()));
        r.Shared<ISettings>(l => new ProvidedSettings(l.All<ISettingsProvider>()));
        r.Shared<ISettingsChanges>(_ => new SettingsChanges());
    }
}
