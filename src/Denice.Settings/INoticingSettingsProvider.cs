// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A provider that is told of every setting read, whichever provider answers it (the diagnostics-script provider, which
/// may not give a setting read before its script was loaded). Internal like <see cref="IWritableSettingsProvider"/>;
/// <see cref="ProvidedSettings.Read{T}"/> tells it.
/// </summary>
internal interface INoticingSettingsProvider : ISettingsProvider
{
    /// <summary>Notes that a setting is being read.</summary>
    /// <param name="setting">The setting.</param>
    void Noticed(Setting setting);
}
