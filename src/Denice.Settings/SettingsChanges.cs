// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// Turns a provider's change into calls to the registered <see cref="ISettingsListener"/>s: each named setting whose read
/// value changes is reported once. None for a restart setting (pending until restart) or when a higher provider overrides
/// it. It keeps nothing: the providers, the catalog and the listeners are fetched at each change, so a test layer's
/// listener is called only while its layer is open.
/// </summary>
internal sealed class SettingsChanges : ISettingsChanges
{
    /// <summary>Initializes a new instance of the <see cref="SettingsChanges"/> class.</summary>
    internal SettingsChanges()
    {
    }

    /// <inheritdoc />
    public void Changed(SettingsProviderId provider, IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        IReadOnlyList<ISettingsProvider> providers = ServiceLookup.All<ISettingsProvider>();
        int index = providers.ToList().FindIndex(each => each.Id == provider);
        ISettingsCatalog catalog = ServiceLookup.Get<ISettingsCatalog>();
        var changed = new List<Setting>();
        foreach (string name in names)
        {
            Setting setting = catalog.Find(name)
                ?? throw new InvalidOperationException($"{provider} reported a change to '{name}', which is not a setting.");
            if (setting.TakesEffect == SettingTakesEffect.Immediately && !OverriddenAbove(setting, providers, index))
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

    private static bool OverriddenAbove(Setting setting, IReadOnlyList<ISettingsProvider> providers, int index)
    {
        for (int above = index + 1; above < providers.Count; above++)
        {
            if (providers[above].Holds(setting) && !providers[above].Answer(setting).PassesThrough)
            {
                return true;
            }
        }

        return false;
    }
}
