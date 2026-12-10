// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Runtime;

/// <summary>
/// Reads the run settings this assembly needs (run-inputs-are-settings) by name, from the catalog: the desktop declares
/// and registers them (each feature declares its own settings), and this assembly cannot see the desktop's declarations.
/// Each value is read through <see cref="ISettings"/> at the moment it is needed.
/// </summary>
internal static class RunInputs
{
    /// <summary>The name of the setting that records the run to a new MP4 file.</summary>
    internal const string Record = "run.record";

    /// <summary>The name of the setting that closes the run after a number of seconds.</summary>
    internal const string Duration = "run.duration";

    /// <summary>The name of the setting that names the diagnostics script the run loads.</summary>
    internal const string DiagnosticsScript = "run.diagnosticsScript";

    /// <summary>Reads a run setting's value now.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="name">The setting's name.</param>
    /// <returns>The value.</returns>
    internal static T Read<T>(string name) => ServiceLookup.Get<ISettings>().Read(Find<T>(name));

    /// <summary>Finds a registered run setting by name.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="name">The setting's name.</param>
    /// <returns>The registered setting.</returns>
    /// <exception cref="InvalidOperationException">No setting of that name and type is registered.</exception>
    internal static Setting<T> Find<T>(string name) =>
        ServiceLookup.Get<ISettingsCatalog>().Find(name) as Setting<T>
            ?? throw new InvalidOperationException($"{name} is not a registered setting of type {typeof(T).Name}.");
}
