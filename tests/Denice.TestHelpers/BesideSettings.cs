// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>Production's <see cref="ISettings"/>, run beside a test layer that fails what it does not fake.</summary>
internal sealed class BesideSettings : SettingsBeside, ISettings
{
    /// <summary>Initializes a new instance of the <see cref="BesideSettings"/> class.</summary>
    /// <param name="beside">The layer beside the test layer.</param>
    internal BesideSettings(Layer beside)
        : base(beside)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<SettingsProviderId> Versioned => Beside(() => ServiceLookup.Get<ISettings>().Versioned);

    /// <inheritdoc />
    public T Read<T>(Setting<T> setting) => Beside(() => ServiceLookup.Get<ISettings>().Read(setting));

    /// <inheritdoc />
    public SettingValue Describe(Setting setting) => Beside(() => ServiceLookup.Get<ISettings>().Describe(setting));

    /// <inheritdoc />
    public Result<SettingValue> Change(Setting setting, string text) => Beside(() => ServiceLookup.Get<ISettings>().Change(setting, text));

    /// <inheritdoc />
    public Result<SettingValue> Reset(Setting setting) => Beside(() => ServiceLookup.Get<ISettings>().Reset(setting));

    /// <inheritdoc />
    public IReadOnlyList<SettingsVersion> Versions(SettingsProviderId provider) => Beside(() => ServiceLookup.Get<ISettings>().Versions(provider));

    /// <inheritdoc />
    public Result<SettingsVersion> Restore(SettingsProviderId provider, int number) => Beside(() => ServiceLookup.Get<ISettings>().Restore(provider, number));

    /// <inheritdoc />
    public SettingsProviderInfo Provider(SettingsProviderId id) => Beside(() => ServiceLookup.Get<ISettings>().Provider(id));
}
