// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// The Default provider: answers every setting with the typed default its own declaration holds, so there is no second
/// table of defaults. Always assigned, null included; read-only and always the lowest provider. It stores nothing, looks
/// nothing up and never calls back into the manager; its manager has validated each default when it was declared.
/// </summary>
internal sealed class ShippedSettingsProvider : ISettingsProvider
{
    /// <summary>Initializes a new instance of the <see cref="ShippedSettingsProvider"/> class.</summary>
    internal ShippedSettingsProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id => SettingsSources.Default;

    /// <inheritdoc />
    public bool Accepts(Setting setting) => true;

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return SettingAssignment.Assigned(setting.DefaultValue);
    }

    /// <inheritdoc />
    public bool IsDirty(Setting setting) => false;
}
