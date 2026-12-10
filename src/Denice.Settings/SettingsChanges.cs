// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Turns a provider's change into calls to the registered <see cref="ISettingsListener"/>s: each named setting whose read
/// value changes is reported once (approved rule: a change, reset or restore raises Changed for each setting whose read
/// value changes). None for a restart setting (pending until restart), when a higher provider overrides it, or when the
/// value code reads stays as it was (a reset of a value equal to the one below it). It keeps nothing: the providers, the
/// catalog and the listeners are fetched at each change, so a test layer's listener is called only while its layer is open.
/// </summary>
internal sealed class SettingsChanges : ISettingsChanges
{
    /// <summary>Initializes a new instance of the <see cref="SettingsChanges"/> class.</summary>
    internal SettingsChanges()
    {
    }

    /// <inheritdoc />
    public void Changed(SettingsProviderId provider, IReadOnlyDictionary<string, SettingAnswer> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        IReadOnlyList<ISettingsProvider> providers = ServiceLookup.All<ISettingsProvider>();
        ISettingsCatalog catalog = ServiceLookup.Get<ISettingsCatalog>();
        var changed = new List<Setting>();
        foreach ((string name, SettingAnswer was) in before)
        {
            Setting setting = catalog.Find(name)
                ?? throw new InvalidOperationException($"{provider} reported a change to '{name}', which is not a setting.");
            if (setting.TakesEffect == SettingTakesEffect.Immediately && ProvidedSettings.ReadValueChanged(setting, providers, provider, was))
            {
                changed.Add(setting);
            }
        }

        foreach (Setting setting in changed)
        {
            foreach (ISettingsListener listener in ServiceLookup.All<ISettingsListener>())
            {
                listener.Changed(setting);
            }
        }
    }
}
