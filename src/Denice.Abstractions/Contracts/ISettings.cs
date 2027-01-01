// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// How application code reads settings and finds their declarations. The one <c>SettingsManager</c> is registered under
/// this interface and under <see cref="ISettingsManager"/>, which manages them. Fetch it with
/// <c>ServiceLookup.Get&lt;ISettings&gt;()</c> at the moment a value is needed, and never store it or a value it returned.
/// </summary>
public interface ISettings
{
    /// <summary>Gets every declared setting, in the order it was declared.</summary>
    IReadOnlyList<Setting> All { get; }

    /// <summary>
    /// Reads a setting: the providers that accept it are asked from the highest down, and the first assigned answer,
    /// null included, decides. A halt, or an assigned value the declaration refuses, fails the read.
    /// </summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="setting">The declared setting.</param>
    /// <returns>The value.</returns>
    T Read<T>(Setting<T> setting);

    /// <summary>Finds the declared setting with exactly this name (names are case-sensitive).</summary>
    /// <param name="name">The name.</param>
    /// <returns>The setting, or <see langword="null"/> when no declared setting has that name.</returns>
    Setting? Find(string name);
}
