// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Values given at launch, for this run only, never saved: the only way a command-line value reaches a setting (one system,
/// no second path). It holds a setting whose <see cref="Setting.CommandLine"/> is true, and is the highest production
/// provider. The parsed settings options reach it once, through <see cref="ICommandLineSettings.Apply"/>.
/// </summary>
internal sealed class CommandLineSettingsProvider : ISettingsProvider, ICommandLineSettings
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="CommandLineSettingsProvider"/> class.</summary>
    internal CommandLineSettingsProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; } = new("command-line");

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
        lock (gate)
        {
            return values.TryGetValue(setting.Name, out string? text) ? SettingAnswer.Value(text) : SettingAnswer.PassThrough;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Apply(IReadOnlyDictionary<Setting, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ISettingsCatalog catalog = ServiceLookup.Get<ISettingsCatalog>();
        var problems = new List<string>();
        foreach ((Setting setting, string text) in values)
        {
            if (!Equals(catalog.Find(setting.Name), setting))
            {
                problems.Add($"--{setting.Name}: {setting.Name} is not a registered setting.");
            }
            else if (!Holds(setting))
            {
                problems.Add($"--{setting.Name}: {setting.Name} is not accepted on the command line.");
            }
            else if (setting.Problem(text) is { } problem)
            {
                problems.Add($"--{setting.Name}: {problem}");
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var changed = new List<string>();
        lock (gate)
        {
            foreach ((Setting setting, string text) in values)
            {
                if (!this.values.TryGetValue(setting.Name, out string? was) || !string.Equals(was, text, StringComparison.Ordinal))
                {
                    this.values[setting.Name] = text;
                    changed.Add(setting.Name);
                }
            }
        }

        if (changed.Count > 0)
        {
            ServiceLookup.Get<ISettingsChanges>().Changed(Id, changed);
        }

        return [];
    }
}
