// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A writable provider that keeps a history of earlier settings to go back to (history-from-providers; Tim: "Maybe history
/// is provided by a settings provider (if it supports it)."): settings.yaml does, the command line and the test provider
/// do not. Internal like <see cref="IWritableSettingsProvider"/>; callers reach it through <see cref="ISettings"/>.
/// </summary>
internal interface IVersionedSettingsProvider : IWritableSettingsProvider
{
    /// <summary>Lists the versions that can be restored.</summary>
    /// <returns>Every version, newest first, ending with version 0.</returns>
    IReadOnlyList<SettingsVersion> Versions();

    /// <summary>Makes one version the current settings.</summary>
    /// <param name="number">The version's number; 0 is every default.</param>
    /// <returns>The version restored, or why it cannot be (no version with that number); nothing is written then.</returns>
    Result<SettingsVersion> Restore(int number);
}
