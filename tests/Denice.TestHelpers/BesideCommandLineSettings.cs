// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>Production's <see cref="ICommandLineSettings"/>, run beside a test layer that fails what it does not fake.</summary>
internal sealed class BesideCommandLineSettings : SettingsBeside, ICommandLineSettings
{
    /// <summary>Initializes a new instance of the <see cref="BesideCommandLineSettings"/> class.</summary>
    /// <param name="beside">The layer beside the test layer.</param>
    internal BesideCommandLineSettings(Layer beside)
        : base(beside)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Apply(IReadOnlyDictionary<Setting, string> values) =>
        Beside(() => ServiceLookup.Get<ICommandLineSettings>().Apply(values));
}
