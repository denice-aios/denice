// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The orb's settings, listed in <see cref="DesktopSettings.Declarations"/> and read through <see cref="ISettings"/> at use.
/// </summary>
internal static class OrbSettings
{
    private const string ZoomName = "orb.zoom";
    private const string ZoomAllowed = "a percentage greater than 0, like 200%";

    /// <summary>
    /// Gets the main camera's zoom from the first frame (Tim, Dec 16): a percentage of the original size, <c>100%</c> (1:1,
    /// today's size, the default) or more, held where the orb fills its area as any zoom is; <c>orb.camera</c> steps change it
    /// during a run from there. Never saved (Tim, Dec 16): given for one run on the command line (<c>--orb.zoom</c>) or in a
    /// diagnostics script's <c>settings</c>, both fixed before the window opens, so it takes effect from the next start like
    /// the run settings. Read from the first frame, so the boot show plays at it, and at each frame until a change of zoom is
    /// asked, for a setting is read where it is used and never stored.
    /// </summary>
    internal static Setting<double> Zoom { get; } = new(
        name: ZoomName,
        description: "The orb's zoom from the first frame, as a percentage of its original size: 100% is today's size, 200% twice it.",
        defaultValue: 1,
        parseNonNull: text => OrbCameraZoom.Share(text) is { } share ? new Ok<double>(share) : Setting.Refuse<double>(ZoomName, text, ZoomAllowed),
        formatNonNull: OrbCameraZoom.Percent,
        validate: share => double.IsFinite(share) && share > 0 ? null : Setting.Refusal(ZoomName, OrbCameraZoom.Percent(share), ZoomAllowed),
        allowsNull: false,
        storage: SettingStorage.None,
        allowCLI: true,
        timing: SettingTiming.AtStartup);
}
