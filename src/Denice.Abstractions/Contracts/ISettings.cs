// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The one door for reading and writing settings. Code, <c>denice settings set</c>, the command line and the UI all go
/// through it; nothing writes to a provider directly. Fetch it with <c>ServiceLookup.Get&lt;ISettings&gt;()</c> at the
/// moment a value is needed, and never store it or a value it returned. A refusal is returned in a <see cref="Result{T}"/>,
/// never thrown. After a change every registered <see cref="ISettingsListener"/> is called.
/// </summary>
public interface ISettings
{
    /// <summary>Gets the providers that keep a history of earlier settings, lowest first.</summary>
    IReadOnlyList<SettingsProviderId> Versioned { get; }

    /// <summary>Reads a setting: the providers that hold it are asked from the top down, and the first answer that is not
    /// pass through decides.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="setting">The setting.</param>
    /// <returns>The value.</returns>
    T Read<T>(Setting<T> setting);

    /// <summary>Tells a setting's value and where it came from, through the same resolution as <see cref="Read{T}"/>.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The setting's value and providers.</returns>
    SettingValue Describe(Setting setting);

    /// <summary>Checks a text with the setting's <see cref="Setting.Problem"/>, then saves it into the highest writable
    /// provider that holds the setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="text">The new value as text.</param>
    /// <returns>The setting as it now is, or why the change is refused; nothing is written when it is refused.</returns>
    Result<SettingValue> Change(Setting setting, string text);

    /// <summary>Removes a setting from the highest writable provider that holds it.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The setting as it now is, or why the reset is refused.</returns>
    Result<SettingValue> Reset(Setting setting);

    /// <summary>Lists the versions a provider that keeps history can bring back.</summary>
    /// <param name="provider">A provider in <see cref="Versioned"/>.</param>
    /// <returns>Every version, newest first, ending with version 0.</returns>
    IReadOnlyList<SettingsVersion> Versions(SettingsProviderId provider);

    /// <summary>Makes one version of a provider that keeps history its current settings.</summary>
    /// <param name="provider">A provider in <see cref="Versioned"/>.</param>
    /// <param name="number">The version's number, as <see cref="Versions"/> lists it; 0 is every default.</param>
    /// <returns>The version restored, or why it cannot be restored; nothing is written when it is refused.</returns>
    Result<SettingsVersion> Restore(SettingsProviderId provider, int number);

    /// <summary>Turns a provider's id back into what a caller shows.</summary>
    /// <param name="id">The provider's id.</param>
    /// <returns>The provider's name and whether it is writable.</returns>
    SettingsProviderInfo Provider(SettingsProviderId id);
}
