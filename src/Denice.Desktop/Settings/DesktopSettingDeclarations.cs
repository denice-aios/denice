// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The settings the desktop declares: the browser's, the web engine's, recording's, the orb's, the boot show's and the run's, registered in the
/// desktop's Registration.Register.
/// </summary>
internal sealed class DesktopSettingDeclarations : ISettingDeclarations
{
    /// <summary>Initializes a new instance of the <see cref="DesktopSettingDeclarations"/> class.</summary>
    internal DesktopSettingDeclarations()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<Setting> Settings { get; } =
    [
        BrowserSettings.Profile,
        BrowserSettings.DebugPort,
        BrowserSettings.GpuCopyTimeout,
        WebEngineSettings.GpuProcess,
        RecordingSettings.Size,
        OrbSettings.Zoom,
        BootSettings.Logo,
        BootSettings.FlipTo,
        RunSettings.Record,
        RunSettings.Duration,
        RunSettings.DiagnosticsScript,
    ];
}
