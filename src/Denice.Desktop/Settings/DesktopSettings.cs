// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The settings the desktop declares, as a plain list: the browser's debugging port, the recording's size, and the run
/// settings (recording.outputPath, run.diagnosticsScript). Runtime declares them on the settings manager.
/// </summary>
public static class DesktopSettings
{
    /// <summary>Gets the desktop's declarations, in order.</summary>
    public static IReadOnlyList<Setting> Declarations { get; } =
    [
        BrowserSettings.DebugPort,
        RecordingSettings.Size,
        RunSettings.RecordingOutputPath,
        RunSettings.DiagnosticsScript,
    ];
}
