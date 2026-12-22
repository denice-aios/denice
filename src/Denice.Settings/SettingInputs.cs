// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// The shared input reader for the launch sources, the command line and the Diagnostics script: one declaration lookup,
/// parsing and validation for both. A batch is checked whole (a name given twice, a name no setting has, a setting the
/// source may not give, or a value its declaration refuses) and either refused whole, with every refusal, or turned into
/// the source's read-only provider and attached to the settings manager in its place in the source precedence. Each
/// source is attached once per execution, before the application's consumers run.
/// </summary>
public static class SettingInputs
{
    /// <summary>
    /// Describes a name that is not one of the given settings, listing the names that are: every declared setting for a
    /// launch input or a settings command, the settings the file may hold for <c>settings.yaml</c>. The one wording of
    /// that refusal.
    /// </summary>
    /// <param name="name">The unknown name.</param>
    /// <param name="among">The settings the name was looked for among.</param>
    /// <returns>The problem, for a message.</returns>
    public static string UnknownNameProblem(string name, IReadOnlyList<Setting> among)
    {
        ArgumentNullException.ThrowIfNull(among);
        return $"'{name}' is not a setting; the settings are {string.Join(", ", among.Select(setting => setting.Name))}";
    }

    /// <summary>Attaches the command line's settings: only settings that allow the command line.</summary>
    /// <param name="inputs">The settings the command line gave.</param>
    /// <returns>Every refusal, each naming its option; empty when the provider is attached.</returns>
    public static IReadOnlyList<string> AttachCommandLine(IReadOnlyList<SettingInput> inputs) =>
        Attach(SettingsSources.CommandLine, setting => setting.AllowCLI, "is not accepted on the command line", inputs);

    /// <summary>Attaches the Diagnostics script's settings: every declared setting.</summary>
    /// <param name="inputs">The settings the script's settings mapping gave; empty when the launch runs no script.</param>
    /// <returns>Every refusal, each naming its line; empty when the provider is attached.</returns>
    public static IReadOnlyList<string> AttachDiagnostics(IReadOnlyList<SettingInput> inputs) =>
        Attach(SettingsSources.Diagnostics, _ => true, "is not accepted by a diagnostics script", inputs);

    // Checks a batch whole and attaches its provider, or returns every refusal and attaches nothing.
    private static List<string> Attach(SettingsProviderId id, Func<Setting, bool> accepts, string refused, IReadOnlyList<SettingInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ISettings settings = ServiceLookup.Get<ISettings>();
        var problems = new List<string>();
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (IGrouping<string, SettingInput> named in inputs.GroupBy(input => input.Name, StringComparer.Ordinal))
        {
            if (Problem(settings, accepts, refused, [.. named], values) is { } problem)
            {
                problems.AddRange(named.Select(each => $"{each.Source}: {problem}."));
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        ISettingsManager manager = ServiceLookup.Get<ISettingsManager>();
        manager.AddProvider(Place(manager.Sources, id), new LaunchSettingsProvider(id, accepts, values));
        return [];
    }

    // Why a batch's inputs of one name are refused; null when the one input is accepted and its value is added.
    private static string? Problem(
        ISettings settings, Func<Setting, bool> accepts, string refused, IReadOnlyList<SettingInput> named, Dictionary<string, object?> values)
    {
        SettingInput input = named[0];
        if (named.Count > 1)
        {
            return $"{input.Name} is given more than once";
        }

        if (settings.Find(input.Name) is not { } setting)
        {
            return UnknownNameProblem(input.Name, settings.All);
        }

        if (!accepts(setting))
        {
            return $"{input.Name} {refused}";
        }

        return setting.Parse(input.Text).Match<string?>(
            value =>
            {
                values[input.Name] = value;
                return null;
            },
            invalid => invalid);
    }

    // The source's place: below every source of the same or higher precedence, above the rest.
    private static int Place(IReadOnlyList<SettingsProviderInfo> sources, SettingsProviderId id)
    {
        int rank = SettingsSources.Rank(id)!.Value;
        int below = sources.ToList().FindIndex(source => SettingsSources.Rank(source.Id) > rank);
        return below < 0 ? sources.Count : below;
    }
}
