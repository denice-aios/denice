// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Every registered setting, by name: the settings of every <see cref="ISettingDeclarations"/> registered with
/// <c>r.Add&lt;ISettingDeclarations&gt;(...)</c>, in that order. Two settings with the same name stop the start, naming both.
/// </summary>
internal sealed class SettingsCatalog : ISettingsCatalog
{
    private readonly Dictionary<string, Setting> byName;

    /// <summary>Initializes a new instance of the <see cref="SettingsCatalog"/> class.</summary>
    /// <param name="declared">Every declared setting, in the order they were declared.</param>
    /// <exception cref="InvalidOperationException">Two settings have the same name.</exception>
    internal SettingsCatalog(IEnumerable<Setting> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        List<Setting> all = [.. declared];
        if (all.GroupBy(setting => setting.Name, StringComparer.Ordinal).FirstOrDefault(same => same.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException(
                $"Two settings are registered with the name {twice.Key}: \"{twice.First().Description}\" and \"{twice.ElementAt(1).Description}\".");
        }

        byName = all.ToDictionary(setting => setting.Name, StringComparer.Ordinal);
        All = [.. all];
    }

    /// <inheritdoc />
    public IReadOnlyList<Setting> All { get; }

    /// <inheritdoc />
    public Setting? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return byName.GetValueOrDefault(name);
    }

    /// <inheritdoc />
    public string UnknownNameProblem(string name) => UnknownNameProblemAmong(name, All);

    /// <summary>
    /// Checks that a setting is the registered one of its name, the one check every door into the settings makes: a
    /// setting nobody registered (or another of the same name) fails when used.
    /// </summary>
    /// <param name="setting">The setting.</param>
    /// <returns>Why it is not the registered setting, or <see langword="null"/> when it is.</returns>
    internal static string? UnregisteredProblem(Setting setting) =>
        Equals(ServiceLookup.Get<ISettingsCatalog>().Find(setting.Name), setting)
            ? null
            : $"{setting.Name} is not a registered setting; declare it in its library's ISettingDeclarations";

    /// <summary>Describes a name that is not one of the given settings, listing the names that are: every registered
    /// setting for the command line, the settings the file may hold for <c>settings.yaml</c>.</summary>
    /// <param name="name">The unknown name.</param>
    /// <param name="among">The settings the name was looked for among.</param>
    /// <returns>The problem, for a message.</returns>
    internal static string UnknownNameProblemAmong(string name, IReadOnlyList<Setting> among) =>
        $"'{name}' is not a setting; the settings are {string.Join(", ", among.Select(setting => setting.Name))}";
}
