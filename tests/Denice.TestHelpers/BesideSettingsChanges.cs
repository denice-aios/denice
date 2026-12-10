// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>Production's <see cref="ISettingsChanges"/>, run beside a test layer that fails what it does not fake.</summary>
internal sealed class BesideSettingsChanges : SettingsBeside, ISettingsChanges
{
    /// <summary>Initializes a new instance of the <see cref="BesideSettingsChanges"/> class.</summary>
    /// <param name="beside">The layer beside the test layer.</param>
    internal BesideSettingsChanges(Layer beside)
        : base(beside)
    {
    }

    /// <inheritdoc />
    public void Changed(SettingsProviderId provider, IReadOnlyCollection<string> names) =>
        Beside(() => ServiceLookup.Get<ISettingsChanges>().Changed(provider, names));
}
