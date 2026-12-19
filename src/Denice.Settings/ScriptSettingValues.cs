// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// The values a diagnostics script gave for its run, never saved, and the settings read before the script was loaded,
/// which it may not give. Registered as the shared <see cref="IScriptSettings"/>; the diagnostics-script provider reads them
/// at each answer. Thread-safe.
/// </summary>
internal sealed class ScriptSettingValues : IScriptSettings
{
    private readonly Lock gate = new();
    private readonly HashSet<string> readBefore = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private bool loaded;

    /// <summary>Initializes a new instance of the <see cref="ScriptSettingValues"/> class: no script loaded, nothing read yet.</summary>
    internal ScriptSettingValues()
    {
    }

    /// <inheritdoc />
    public void Noticed(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            if (!loaded)
            {
                readBefore.Add(setting.Name);
            }
        }
    }

    /// <inheritdoc />
    public string? Problem(Setting setting, string text)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(text);
        if (SettingsCatalog.UnregisteredProblem(setting) is { } unregistered)
        {
            return unregistered;
        }

        lock (gate)
        {
            if (readBefore.Contains(setting.Name))
            {
                return $"{setting.Name} was read before this script was loaded";
            }
        }

        return setting.Problem(text) is { } refused ? refused.TrimEnd('.') : null;
    }

    /// <inheritdoc />
    public void Apply(IReadOnlyDictionary<Setting, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach ((Setting setting, string text) in values)
        {
            if (Problem(setting, text) is { } problem)
            {
                throw new ArgumentException($"A script may not give {setting.Name} '{text}': {problem}.", nameof(values));
            }
        }

        lock (gate)
        {
            loaded = true;
            foreach ((Setting setting, string text) in values)
            {
                this.values[setting.Name] = text;
            }
        }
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
