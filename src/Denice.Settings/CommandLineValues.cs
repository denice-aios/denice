// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// The values the command line gave for this run, never saved: the parsed settings options reach them once, through
/// <see cref="Apply"/>. Registered as the shared <see cref="ICommandLineSettings"/>; the command-line provider reads them
/// at each answer. A test that needs its own command line uses <c>t.Use&lt;ICommandLineSettings&gt;(new CommandLineValues())</c>.
/// </summary>
internal sealed class CommandLineValues : ICommandLineSettings
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="CommandLineValues"/> class, with no values.</summary>
    internal CommandLineValues()
    {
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
            else if (!CommandLineSettingsProvider.Takes(setting))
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
            ServiceLookup.Get<ISettingsChanges>().Changed(CommandLineSettingsProvider.Name, changed);
        }

        return [];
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
}
