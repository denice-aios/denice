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
        var problems = new List<string>();
        foreach ((Setting setting, string text) in values)
        {
            if (Problem(setting, text) is { } problem)
            {
                problems.Add($"{OptionName(setting)}: {problem}");
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var changed = new Dictionary<string, SettingAnswer>(StringComparer.Ordinal);
        lock (gate)
        {
            foreach ((Setting setting, string text) in values)
            {
                bool had = this.values.TryGetValue(setting.Name, out string? was);
                if (!had || !string.Equals(was, text, StringComparison.Ordinal))
                {
                    this.values[setting.Name] = text;
                    changed[setting.Name] = had ? SettingAnswer.Value(was!) : SettingAnswer.PassThrough;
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
    public string OptionName(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return "--" + setting.Name;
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

    // Why the command line may not give a setting this text: it is not the registered setting, the command line may not
    // give it, or the setting refuses the text; null when it may.
    private static string? Problem(Setting setting, string text)
    {
        if (SettingsCatalog.UnregisteredProblem(setting) is { } unregistered)
        {
            return unregistered + ".";
        }

        return setting.CommandLine ? setting.Problem(text) : $"{setting.Name} is not accepted on the command line.";
    }
}
