// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Settings;
using Denice.Updates;

namespace Denice.Runtime;

/// <summary>
/// The features' setting declarations, declared on the settings manager after the fixed registration chain and before
/// the command-line options are built: the desktop's and Updates'. Declaring the same lists again changes nothing.
/// </summary>
internal static class RuntimeSettings
{
    /// <summary>Declares every feature's settings.</summary>
    /// <param name="manager">The settings manager.</param>
    internal static void DeclareSettings(ISettingsManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        manager.DeclareSettings(DesktopSettings.Declarations);
        manager.DeclareSettings(UpdateSettings.Declarations);
    }
}
