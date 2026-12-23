// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// The one settings manager, registered under <see cref="ISettings"/> and <see cref="ISettingsManager"/>. It owns its
/// declarations and its ordered providers; neither is registered in the lookup. Reads, descriptions, changes and resets
/// use one resolver, so they cannot disagree, and every operation checks that its declaration belongs to this manager.
/// Reads and mutations are serialized by one lock; each provider protects its own store. It makes no lookup calls.
/// </summary>
internal sealed class SettingsManager : ISettings, ISettingsManager
{
    private readonly Lock gate = new();
    private readonly SettingsCatalogue catalogue = new();
    private readonly SettingsResolver resolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsManager"/> class for production: its own Local and Default
    /// providers, in that order; the launch providers are attached during setup.
    /// </summary>
    internal SettingsManager()
    {
        resolver = new SettingsResolver([new SettingsFileProvider(() => catalogue.All), new ShippedSettingsProvider()]);
    }

    /// <summary>Initializes a new instance of the <see cref="SettingsManager"/> class with given declarations and providers.</summary>
    /// <param name="declarations">The settings it declares.</param>
    /// <param name="providers">Its providers, highest first.</param>
    internal SettingsManager(IReadOnlyList<Setting> declarations, IReadOnlyList<ISettingsProvider> providers)
    {
        resolver = new SettingsResolver(providers);
        catalogue.Declare(declarations);
    }

    /// <inheritdoc />
    public IReadOnlyList<Setting> All
    {
        get
        {
            lock (gate)
            {
                return catalogue.All;
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SettingsProviderInfo> Sources
    {
        get
        {
            lock (gate)
            {
                return [.. resolver.Providers.Select(provider => new SettingsProviderInfo(provider.Id, provider.Id.Value, provider is IWritableSettingsProvider))];
            }
        }
    }

    /// <inheritdoc />
    public void DeclareSettings(IReadOnlyList<Setting> declarations)
    {
        lock (gate)
        {
            catalogue.Declare(declarations);
        }
    }

    /// <inheritdoc />
    public Setting? Find(string name)
    {
        lock (gate)
        {
            return catalogue.Find(name);
        }
    }

    /// <inheritdoc />
    public T Read<T>(Setting<T> setting)
    {
        lock (gate)
        {
            return (T)Resolve(setting).Value!;
        }
    }

    /// <inheritdoc />
    public SettingValue Describe(Setting setting)
    {
        lock (gate)
        {
            return resolver.Describe(setting, Resolve(setting));
        }
    }

    /// <inheritdoc />
    public ProviderSettingValue Inspect(Setting setting, SettingsProviderId provider)
    {
        lock (gate)
        {
            catalogue.Require(setting);
            ISettingsProvider found = resolver.Find(provider);
            return found.Accepts(setting)
                ? new ProviderSettingValue(provider, found.Read(setting), found.IsDirty(setting))
                : new ProviderSettingValue(provider, SettingAssignment.Unassigned, IsDirty: false);
        }
    }

    /// <inheritdoc />
    public Result<SettingValue> Change(Setting setting, string? text)
    {
        lock (gate)
        {
            catalogue.Require(setting);
            return setting.Parse(text).Match(value => Save(setting, SettingAssignment.Assigned(value)), problem => new Refused<SettingValue>(problem));
        }
    }

    /// <inheritdoc />
    public Result<SettingValue> ChangeValue<T>(Setting<T> setting, T value)
    {
        lock (gate)
        {
            catalogue.Require(setting);
            return setting.Validate(value) is { } problem
                ? new Refused<SettingValue>(problem)
                : Save(setting, SettingAssignment.Assigned(value));
        }
    }

    /// <inheritdoc />
    public Result<SettingValue> Reset(Setting setting)
    {
        lock (gate)
        {
            catalogue.Require(setting);
            return Save(setting, SettingAssignment.Unassigned);
        }
    }

    /// <inheritdoc />
    public void AddProvider(int index, ISettingsProvider provider)
    {
        lock (gate)
        {
            resolver.Insert(index, provider);
        }
    }

    // Why a setting has no writer: None has no persistent storage, Server has no provider yet; nothing falls back to
    // another storage category.
    private static string NoWriter(Setting setting) => setting.Storage switch
    {
        SettingStorage.None => $"{setting.Name} cannot be saved: it has no persistent storage",
        SettingStorage.Server => $"{setting.Name} cannot be saved: its Server storage is not available",
        _ => $"{setting.Name} cannot be saved: no writable settings provider accepts it",
    };

    // Resolves a declared setting and validates the answer: an assigned value the declaration refuses fails the read; it
    // never falls through to a lower provider.
    private SettingsResolver.Resolved Resolve(Setting setting)
    {
        catalogue.Require(setting);
        SettingsResolver.Resolved resolved = resolver.Resolve(setting);
        return setting.Validate(resolved.Value) is { } problem
            ? throw new InvalidOperationException(
                $"{resolver.Providers[resolved.Index].Id} gave {setting.Name} the value '{resolved.Value?.ToString() ?? "null"}', which it refuses: {problem}")
            : resolved;
    }

    // Writes an already validated assignment to the setting's writer; a refusal changes nothing.
    private Result<SettingValue> Save(Setting setting, SettingAssignment assignment)
    {
        int writer = resolver.WriterIndex(setting);
        if (writer < 0)
        {
            return new Refused<SettingValue>(NoWriter(setting));
        }

        return ((IWritableSettingsProvider)resolver.Providers[writer]).Write(setting, assignment) is { } problem
            ? new Refused<SettingValue>(problem)
            : new Ok<SettingValue>(resolver.Describe(setting, Resolve(setting)));
    }
}
