// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One source of settings. Every source has this shape: a plain store of names and text that decides which settings it may
/// hold with one rule, <see cref="Holds"/>, written once from the setting's own facts. Providers are registered with
/// <c>r.Add&lt;ISettingsProvider&gt;(...)</c>; the order of those lines is the order of the providers, and a provider
/// registered later wins.
/// </summary>
public interface ISettingsProvider
{
    /// <summary>Gets the provider's own name.</summary>
    SettingsProviderId Id { get; }

    /// <summary>Gets a value indicating whether the provider may hold a setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when the provider may answer it.</returns>
    bool Holds(Setting setting);

    /// <summary>Answers a setting the provider holds.</summary>
    /// <param name="setting">The setting; only asked for one it holds.</param>
    /// <returns>A value, pass through, or halt.</returns>
    SettingAnswer Answer(Setting setting);
}
