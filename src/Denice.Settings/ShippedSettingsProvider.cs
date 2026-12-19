// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// What ships: answers every setting with its own default, so nothing outside the setting repeats a default. Always the
/// lowest provider. Its values never change.
/// </summary>
internal sealed class ShippedSettingsProvider : ISettingsProvider
{
    /// <summary>Initializes a new instance of the <see cref="ShippedSettingsProvider"/> class.</summary>
    internal ShippedSettingsProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; } = new("shipped");

    /// <inheritdoc />
    public bool Holds(Setting setting) => true;

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return SettingAnswer.Value(setting.DefaultText);
    }
}
