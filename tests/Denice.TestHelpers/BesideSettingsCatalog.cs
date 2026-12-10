// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>Production's <see cref="ISettingsCatalog"/>, run beside a test layer that fails what it does not fake.</summary>
internal sealed class BesideSettingsCatalog : SettingsBeside, ISettingsCatalog
{
    /// <summary>Initializes a new instance of the <see cref="BesideSettingsCatalog"/> class.</summary>
    /// <param name="beside">The layer beside the test layer.</param>
    internal BesideSettingsCatalog(Layer beside)
        : base(beside)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<Setting> All => Beside(() => ServiceLookup.Get<ISettingsCatalog>().All);

    /// <inheritdoc />
    public Setting? Find(string name) => Beside(() => ServiceLookup.Get<ISettingsCatalog>().Find(name));
}
