// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Manages settings: their declarations, the ordered providers, inspection, and saving. The one <c>SettingsManager</c> is
/// registered under this interface and under <see cref="ISettings"/>; application code reads through
/// <see cref="ISettings"/> and manages through this interface. A refusal is returned in a <see cref="Result{T}"/>, never
/// thrown.
/// </summary>
public interface ISettingsManager
{
    /// <summary>Gets the providers, highest priority first.</summary>
    IReadOnlyList<SettingsProviderInfo> Sources { get; }

    /// <summary>
    /// Declares settings. The same declaration object may be declared again; another declaration with a name already
    /// declared, or one whose default its own validation refuses, is refused before anything is declared.
    /// </summary>
    /// <param name="declarations">The settings, in order.</param>
    void DeclareSettings(IReadOnlyList<Setting> declarations);

    /// <summary>
    /// Tells a setting's value, the provider it came from, where a change would be saved, and a higher provider that
    /// overrides that destination, all from the same selection as <see cref="ISettings.Read{T}"/>.
    /// </summary>
    /// <param name="setting">The declared setting.</param>
    /// <returns>The setting's value and providers.</returns>
    SettingValue Describe(Setting setting);

    /// <summary>Tells one provider's current assignment for a setting and whether it differs from what it loaded.</summary>
    /// <param name="setting">The declared setting.</param>
    /// <param name="provider">The provider's id.</param>
    /// <returns>The provider's current assignment and dirty flag.</returns>
    ProviderSettingValue Inspect(Setting setting, SettingsProviderId provider);

    /// <summary>
    /// Parses a text through the setting's declaration and saves it into the setting's writable provider. A null text is
    /// an explicit null assignment.
    /// </summary>
    /// <param name="setting">The declared setting.</param>
    /// <param name="text">The new value as text, or <see langword="null"/> for null.</param>
    /// <returns>The setting as it now is, or why the change is refused; nothing is changed when it is refused.</returns>
    Result<SettingValue> Change(Setting setting, string? text);

    /// <summary>Validates a typed value through the setting's declaration and saves it as <see cref="Change"/> does.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="setting">The declared setting.</param>
    /// <param name="value">The new value.</param>
    /// <returns>The setting as it now is, or why the change is refused; nothing is changed when it is refused.</returns>
    Result<SettingValue> ChangeValue<T>(Setting<T> setting, T value);

    /// <summary>Removes the setting's assignment from its writable provider, so lower providers answer it.</summary>
    /// <param name="setting">The declared setting.</param>
    /// <returns>The setting as it now is, or why the reset is refused.</returns>
    Result<SettingValue> Reset(Setting setting);

    /// <summary>
    /// Inserts a provider into the ordered list during setup; index 0 is the highest priority. A provider whose id is
    /// already in the list, or a place contrary to the source precedence, is refused before the list changes.
    /// </summary>
    /// <param name="index">The provider's place in the list.</param>
    /// <param name="provider">The provider.</param>
    void AddProvider(int index, ISettingsProvider provider);
}
