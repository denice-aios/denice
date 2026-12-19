// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Values given at launch, for this run only, never saved: the only way a command-line value reaches a setting (one system,
/// no second path). It holds a setting whose <see cref="Setting.CommandLine"/> is true, and is the highest production
/// provider. It holds no values: each answer reads the shared <see cref="ICommandLineSettings"/>,
/// which the parsed settings options reach once, through <see cref="ICommandLineSettings.Apply"/>.
/// </summary>
internal sealed class CommandLineSettingsProvider : ISettingsProvider
{
    /// <summary>Initializes a new instance of the <see cref="CommandLineSettingsProvider"/> class.</summary>
    internal CommandLineSettingsProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id => Name;

    /// <summary>Gets the command-line provider's id.</summary>
    internal static SettingsProviderId Name { get; } = new("command-line");

    /// <inheritdoc />
    public bool Holds(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting.CommandLine;
    }

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ServiceLookup.Get<ICommandLineSettings>().Answer(setting);
    }
}
