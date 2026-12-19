// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A provider <see cref="ISettings.Change"/> and <see cref="ISettings.Reset"/> can save into. It is internal, so nothing
/// outside this assembly writes to a provider directly: every write goes through <see cref="ISettings"/>, which has
/// already checked the value.
/// </summary>
internal interface IWritableSettingsProvider : ISettingsProvider
{
    /// <summary>Saves a setting's value.</summary>
    /// <param name="setting">A setting the provider holds.</param>
    /// <param name="text">The value, already checked by <see cref="ISettings.Change"/>.</param>
    /// <returns>Why the provider cannot save it, or <see langword="null"/> when it is saved.</returns>
    string? Change(Setting setting, string text);

    /// <summary>Removes a setting, so the providers below decide it again.</summary>
    /// <param name="setting">A setting the provider holds.</param>
    /// <returns>Why the provider cannot save it, or <see langword="null"/> when it is removed.</returns>
    string? Reset(Setting setting);

    /// <summary>
    /// Tells what the provider will answer for a <see cref="SettingTakesEffect.NextStart"/> setting after the next start,
    /// when that differs from what it answers now.
    /// </summary>
    /// <param name="setting">A setting the provider holds.</param>
    /// <returns>The answer waiting for the restart, or <see langword="null"/> when nothing is waiting.</returns>
    SettingAnswer? Pending(Setting setting);
}
