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
        return Takes(setting);
    }

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ServiceLookup.Get<ICommandLineSettings>().Answer(setting);
    }

    /// <summary>Whether the command line may give a setting: only one whose <see cref="Setting.CommandLine"/> is true.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when the command line may give it.</returns>
    internal static bool Takes(Setting setting) => setting.CommandLine;

    /// <summary>The command-line option that gives a setting: <c>--&lt;setting name&gt;</c>.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The option's name.</returns>
    internal static string OptionName(Setting setting) => "--" + setting.Name;
}
