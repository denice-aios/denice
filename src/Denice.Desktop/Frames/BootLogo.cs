// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The boot show's logo (Tim, Dec 15: "Boot uses the real showLogo with the logo->logo coin flip"): the logo the boot show
/// forms (<see cref="BootSettings.Logo"/>) flipping into the logo its coin turns to (<see cref="BootSettings.FlipTo"/>, or
/// the boot logo itself when none is set), each the embedded AAIE mark when none is set. Read as the run starts, before the
/// window opens; a logo that cannot be shown is refused with one run-output line, <c>boot logo=refused reason="&lt;why&gt;"
/// ms=&lt;run ms&gt;</c>, and the boot show forms the AAIE mark flipping into itself instead.
/// </summary>
internal static class BootLogo
{
    /// <summary>Gets what the boot logo is: a logo flipping into a logo.</summary>
    /// <param name="logo">The boot logo's coin file, or <see langword="null"/> for the AAIE mark.</param>
    /// <param name="flipTo">The coin file of the logo it flips into, or <see langword="null"/> for the boot logo itself.</param>
    /// <returns>The content.</returns>
    internal static OrbLogoFlip Content(string? logo, string? flipTo) => new(new OrbLogo(logo), new OrbLogo(flipTo ?? logo));

    /// <summary>Sets the boot show's logo on the orb's stack from the settings, read now, falling back to the AAIE mark.</summary>
    internal static void Set()
    {
        ISettings settings = ServiceLookup.Get<ISettings>();
        OrbLogoFlip content = Content(settings.Read(BootSettings.Logo), settings.Read(BootSettings.FlipTo));

        // The stack is found before the figure is made, so nothing can fail between making it and handing it over.
        OrbStack stack = ServiceLookup.Get<OrbStack>();
        OrbFigure? figure = OrbFigures.TryOf(content, out string? why);
        if (figure == null)
        {
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"boot logo=refused reason=\"{why!.Replace('"', '\'')}\" ms={ServiceLookup.Get<IRunClock>().Milliseconds}"));
            return;
        }

        // The stack owns the boot logo's figure until the run's frames take it.
        stack.Boot(figure, content);
    }
}
