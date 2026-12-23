// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One source of setting values, owned by a <c>SettingsManager</c> and never registered in the lookup. Whether it accepts
/// a setting is decided from the setting's own facts, separately from whether it currently holds an assignment.
/// </summary>
public interface ISettingsProvider
{
    /// <summary>Gets the provider's id.</summary>
    SettingsProviderId Id { get; }

    /// <summary>Gets a value indicating whether the provider may supply and, when writable, save a setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when the setting is eligible for this provider.</returns>
    bool Accepts(Setting setting);

    /// <summary>Gets the provider's current assignment for a setting it accepts.</summary>
    /// <param name="setting">The setting; only asked for one it accepts.</param>
    /// <returns>The assignment, or <see cref="SettingAssignment.Unassigned"/> to pass the read to the next provider.</returns>
    SettingAssignment Read(Setting setting);

    /// <summary>
    /// Gets a value indicating whether the provider's current assignment of an <see cref="SettingTiming.AtStartup"/>
    /// setting differs from the assignment it loaded; always false for an <see cref="SettingTiming.Immediate"/> setting.
    /// </summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when the assignment changed since it loaded.</returns>
    bool IsDirty(Setting setting);
}
