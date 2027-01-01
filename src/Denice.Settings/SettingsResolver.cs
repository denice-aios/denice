// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A settings manager's ordered providers, highest first, and the one selection its reads, descriptions and writes share:
/// a read asks the providers that accept the setting from the top down and stops at the first assignment, null included;
/// the writer is the first writable provider that accepts it, found with the same check and without reading anything.
/// Not thread-safe: its manager serializes every use.
/// </summary>
internal sealed class SettingsResolver
{
    private readonly List<ISettingsProvider> providers;

    /// <summary>Initializes a new instance of the <see cref="SettingsResolver"/> class.</summary>
    /// <param name="ordered">The providers, highest first.</param>
    /// <exception cref="InvalidOperationException">Two providers have the same id, or the order is contrary to the source
    /// precedence.</exception>
    internal SettingsResolver(IReadOnlyList<ISettingsProvider> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        Check(ordered);
        providers = [.. ordered];
    }

    /// <summary>Gets the providers, highest first.</summary>
    internal IReadOnlyList<ISettingsProvider> Providers => providers;

    /// <summary>Inserts a provider, or refuses it before the list changes.</summary>
    /// <param name="index">The provider's place; 0 is the highest.</param>
    /// <param name="provider">The provider.</param>
    /// <exception cref="ArgumentOutOfRangeException">The place is outside the list.</exception>
    /// <exception cref="InvalidOperationException">The provider's id is already in the list, or its place is contrary to
    /// the source precedence.</exception>
    internal void Insert(int index, ISettingsProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, providers.Count);
        List<ISettingsProvider> next = [.. providers];
        next.Insert(index, provider);
        Check(next);
        providers.Insert(index, provider);
    }

    /// <summary>Finds a provider by its id.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The provider.</returns>
    /// <exception cref="InvalidOperationException">No provider has the id.</exception>
    internal ISettingsProvider Find(SettingsProviderId id) =>
        providers.FirstOrDefault(provider => provider.Id == id) ?? throw new InvalidOperationException($"No settings provider has the id {id}.");

    /// <summary>
    /// Resolves a setting: the first provider from the top that accepts it and assigns it supplies the value. A provider
    /// below is never read once one above has answered.
    /// </summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The value and the index of the provider that supplied it.</returns>
    /// <exception cref="InvalidOperationException">No provider assigns the setting.</exception>
    internal Resolved Resolve(Setting setting)
    {
        for (int index = 0; index < providers.Count; index++)
        {
            ISettingsProvider provider = providers[index];
            if (provider.Accepts(setting) && provider.Read(setting) is { IsAssigned: true } assignment)
            {
                return new Resolved(assignment.Value, index);
            }
        }

        throw new InvalidOperationException($"No settings provider answers {setting.Name}.");
    }

    /// <summary>Finds the provider a change or reset of a setting writes to: the first writable one that accepts it.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>Its index, or -1 when none does.</returns>
    internal int WriterIndex(Setting setting) =>
        providers.FindIndex(provider => provider is IWritableSettingsProvider && provider.Accepts(setting));

    /// <summary>Describes a resolved setting: where its value came from, its writer, and a higher provider overriding the
    /// writer, without reading any provider again.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="resolved">Its resolution.</param>
    /// <returns>The description.</returns>
    internal SettingValue Describe(Setting setting, Resolved resolved)
    {
        int writer = WriterIndex(setting);
        SettingsProviderId? writesTo = writer < 0 ? null : providers[writer].Id;
        SettingsProviderId? overriddenBy = writer >= 0 && resolved.Index < writer ? providers[resolved.Index].Id : null;
        return new SettingValue(setting, resolved.Value, providers[resolved.Index].Id, writesTo, overriddenBy);
    }

    // Refuses two providers with the same id, and a provider placed above a source with higher precedence.
    private static void Check(IReadOnlyList<ISettingsProvider> ordered)
    {
        if (ordered.GroupBy(provider => provider.Id).FirstOrDefault(same => same.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"Two settings providers have the id {twice.Key}.");
        }

        ISettingsProvider? above = null;
        foreach (ISettingsProvider provider in ordered)
        {
            if (SettingsSources.Rank(provider.Id) is not { } rank)
            {
                continue;
            }

            if (above is not null && SettingsSources.Rank(above.Id) > rank)
            {
                throw new InvalidOperationException($"The {provider.Id} settings provider cannot be placed below the {above.Id} settings provider.");
            }

            above = provider;
        }
    }

    /// <summary>A resolved value and the index of the provider that supplied it.</summary>
    /// <param name="Value">The value.</param>
    /// <param name="Index">The provider's index.</param>
    internal readonly record struct Resolved(object? Value, int Index);
}
