// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The boot show's settings: the logo the boot show forms and the logo its coin flips into (Tim, Dec 15: the boot show is the
/// first showing on the orb's stack, the logo to logo coin flip). Each is a logo's coin file (<see cref="OrbLogo"/>); none is
/// the embedded Adaptive AI Enterprise mark. A logo that cannot be shown is refused as the window opens, and the boot show
/// forms the AAIE mark instead. Saved, or given for one run on the command line (<c>--boot.logo</c>, <c>--boot.flipTo</c>);
/// a change shows from the next start. Listed in the desktop's declarations (DesktopSettings.Declarations), which Runtime declares.
/// </summary>
public sealed record BootSettings
{
    /// <summary>The logo the boot show forms: a logo's coin file; none is the embedded AAIE mark.</summary>
    public static readonly Setting<string?> Logo = LogoFile(
        "boot.logo",
        "The logo the boot show forms: a logo's coin file. Empty is the Adaptive AI Enterprise mark.");

    /// <summary>The logo the boot show's coin flips into: a logo's coin file; none flips into the boot logo itself.</summary>
    public static readonly Setting<string?> FlipTo = LogoFile(
        "boot.flipTo",
        "The logo the boot show's coin flips into: a logo's coin file. Empty flips into the boot logo itself.");

    // A logo's coin file; empty text is none.
    private static Setting<string?> LogoFile(string name, string description) => new(
        name: name,
        description: description,
        defaultValue: null,
        parseNonNull: text => new Ok<string?>(text.Length > 0 ? text : null),
        formatNonNull: value => value ?? string.Empty,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.Local,
        allowCLI: true,
        timing: SettingTiming.AtStartup);
}
