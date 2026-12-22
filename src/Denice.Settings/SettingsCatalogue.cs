// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A settings manager's own declarations, by name: the one catalogue its reads, writes and providers check a setting
/// against. The same declaration object may be declared again; another declaration of a name already declared, or one
/// whose default its own validation refuses, is refused before anything is added. Not thread-safe: its manager serializes
/// every use.
/// </summary>
internal sealed class SettingsCatalogue
{
    private readonly Dictionary<string, Setting> byName = new(StringComparer.Ordinal);
    private readonly List<Setting> all = [];

    /// <summary>Initializes a new instance of the <see cref="SettingsCatalogue"/> class with no declarations.</summary>
    internal SettingsCatalogue()
    {
    }

    /// <summary>Gets every declared setting, in the order it was declared.</summary>
    internal IReadOnlyList<Setting> All => [.. all];

    /// <summary>
    /// Describes a name that is not one of the given settings, listing the names that are: every declared setting for a
    /// launch input, the settings the file may hold for <c>settings.yaml</c>.
    /// </summary>
    /// <param name="name">The unknown name.</param>
    /// <param name="among">The settings the name was looked for among.</param>
    /// <returns>The problem, for a message.</returns>
    internal static string UnknownNameProblemAmong(string name, IReadOnlyList<Setting> among) =>
        $"'{name}' is not a setting; the settings are {string.Join(", ", among.Select(setting => setting.Name))}";

    /// <summary>Declares settings, all or none.</summary>
    /// <param name="declarations">The settings, in order.</param>
    /// <exception cref="InvalidOperationException">A name is declared by another setting, or a default is refused by its
    /// own setting's validation; nothing is declared.</exception>
    internal void Declare(IReadOnlyList<Setting> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        var adding = new Dictionary<string, Setting>(StringComparer.Ordinal);
        foreach (Setting setting in declarations)
        {
            if (setting is null)
            {
                throw new ArgumentException("A declaration is null.", nameof(declarations));
            }

            Setting? declared = byName.GetValueOrDefault(setting.Name) ?? adding.GetValueOrDefault(setting.Name);
            if (declared is not null && !ReferenceEquals(declared, setting))
            {
                throw new InvalidOperationException(
                    $"Two settings are declared with the name {setting.Name}: \"{declared.Description}\" and \"{setting.Description}\".");
            }

            if (setting.Validate(setting.DefaultValue) is { } problem)
            {
                throw new InvalidOperationException($"{setting.Name} declares a default its own validation refuses: {problem}.");
            }

            adding[setting.Name] = setting;
        }

        foreach (Setting setting in declarations.Where(setting => !byName.ContainsKey(setting.Name)).Distinct(ReferenceEqualityComparer.Instance).Cast<Setting>())
        {
            byName.Add(setting.Name, setting);
            all.Add(setting);
        }
    }

    /// <summary>Finds the declared setting with exactly this name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The setting, or <see langword="null"/> when none has that name.</returns>
    internal Setting? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return byName.GetValueOrDefault(name);
    }

    /// <summary>Checks that a setting is this catalogue's declaration of its name, the check every operation makes.</summary>
    /// <param name="setting">The setting.</param>
    /// <exception cref="InvalidOperationException">The setting is not this catalogue's declaration of its name.</exception>
    internal void Require(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (!ReferenceEquals(byName.GetValueOrDefault(setting.Name), setting))
        {
            throw new InvalidOperationException($"{setting.Name} is not a declared setting of this settings manager.");
        }
    }
}
