// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// The orb's actions (Tim, Dec 15: "Orb capabilities consumed by the system, controllable by diagnostics scripts"): each asks
/// the orb's display stack (<see cref="IOrbDisplay"/>) to show something for <c>seconds</c> once fully formed, at a
/// <c>priority</c> (<c>ambient</c>, <c>normal</c>, the default, or <c>alert</c>; the boot priority is the boot show's
/// alone), and returns once the showing has finished. <c>orb.logo</c> shows a logo (<c>file:</c> its coin file, or the
/// AAIE mark when left out); <c>orb.flip</c> shows a logo that flips into a second (<c>front:</c> and <c>back:</c>, each
/// the AAIE mark when left out); <c>orb.text</c> writes <c>text:</c> in a built-in <c>font:</c> (<c>noto-sans</c>,
/// <c>opendyslexic</c>, <c>atkinson-hyperlegible-next</c> or <c>lexend</c>), at a <c>weight:</c> (<c>regular</c>, the
/// default, or <c>bold</c>), in a <c>colour:</c> (<c>"#rrggbb"</c>) or a left-to-right <c>gradient:</c>
/// (<c>[ "#rrggbb", "#rrggbb" ]</c>), never both, or the core's own light when neither; <c>orb.image</c> shows an image's prebuilt
/// point <c>file:</c>. A showing the orb refuses fails its step with the reason. <c>orb.clear</c> ends every showing the
/// script has asked for that has not ended. Files are taken from the current directory. <c>orb.camera</c> sets a
/// <c>camera:</c>'s <c>zoom:</c>, a percentage of the original size (<c>200%</c> is 2:1), over <c>seconds</c>, at once when
/// left out, and returns once the camera has reached it (<see cref="IOrbCameras"/>); asking it to <c>move:</c>,
/// <c>pan:</c> or <c>rotate:</c> a locked camera, such as the main camera, is refused when the script loads.
/// </summary>
internal static class OrbActions
{
    private static readonly ActionParameter Seconds = ActionParameter.Seconds("seconds");

    private static readonly ActionParameter Priority = ActionParameter.Choice(
        "priority",
        ("ambient", OrbPriority.Ambient),
        ("normal", OrbPriority.Normal),
        ("alert", OrbPriority.Alert)).Optional(OrbPriority.Normal);

    private static readonly ActionParameter Font = ActionParameter.Choice(
        "font",
        ("noto-sans", OrbFont.NotoSans),
        ("opendyslexic", OrbFont.OpenDyslexic),
        ("atkinson-hyperlegible-next", OrbFont.AtkinsonHyperlegibleNext),
        ("lexend", OrbFont.Lexend));

    private static readonly ActionParameter Weight = ActionParameter.Choice("weight", ("regular", OrbWeight.Regular), ("bold", OrbWeight.Bold)).Optional(OrbWeight.Regular);

    private static readonly ActionParameter Colour = ActionParameter.Colour("colour").Optional(null);

    private static readonly ActionParameter Gradient = ActionParameter.Gradient("gradient").Optional(null).Apart(Colour);

    private static readonly ActionParameter Camera = ActionParameter.Camera("camera");
    private static readonly ActionParameter Zoom = ActionParameter.Zoom("zoom");
    private static readonly ActionParameter Change = ActionParameter.Seconds("seconds").Optional(TimeSpan.Zero);
    private static readonly ActionParameter Move = Motion("move", OrbCameraMotion.Move);
    private static readonly ActionParameter Pan = Motion("pan", OrbCameraMotion.Pan);
    private static readonly ActionParameter Rotate = Motion("rotate", OrbCameraMotion.Rotate);

    private static readonly ActionParameter Logo = ActionParameter.Text("file").Optional(null);
    private static readonly ActionParameter Front = ActionParameter.Text("front").Optional(null);
    private static readonly ActionParameter Back = ActionParameter.Text("back").Optional(null);
    private static readonly ActionParameter Words = ActionParameter.Text("text");
    private static readonly ActionParameter Image = ActionParameter.Text("file");

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
    [
        ScriptAction.Of("orb.logo", [Logo, Seconds, Priority], ShowLogo, _ => new StepWords("Showing the logo", "The logo was shown")),
        ScriptAction.Of("orb.flip", [Front, Back, Seconds, Priority], ShowFlip, _ => new StepWords("Flipping the logo", "The logo flipped")),
        ScriptAction.Of("orb.text", [Words, Font, Weight, Colour, Gradient, Seconds, Priority], ShowText, values => new StepWords($"Writing “{values[0]}”", $"“{values[0]}” was written")),
        ScriptAction.Of("orb.image", [Image, Seconds, Priority], ShowImage, _ => new StepWords("Showing the image", "The image was shown")),
        ScriptAction.Of("orb.clear", Clear, new StepWords("Clearing the orb", "The orb is clear")),
        ScriptAction.Of("orb.camera", [Camera, Zoom, Change, Move, Pan, Rotate], Aim, values => new StepWords($"Zooming camera {((OrbCamera)values[0]!).Name} to {OrbCameraZoom.Percent((double)values[1]!)}", $"Camera {((OrbCamera)values[0]!).Name} zoomed to {OrbCameraZoom.Percent((double)values[1]!)}")),
    ];

    // A motion of a camera in 3D space, which orb.camera names only to refuse: a locked camera never takes one, and no
    // camera moves yet.
    private static ActionParameter Motion(string name, OrbCameraMotion motion) =>
        ActionParameter.Refusing(name, Camera, camera => ((OrbCamera)camera!).Refusal(motion) ?? $"camera {((OrbCamera)camera!).Name} cannot {name} yet: only zoom is built");

    // Asks the camera for the zoom and returns once it has reached it, unless the run is stopping.
    private static void Aim(OrbCamera camera, double zoom, TimeSpan seconds, CancellationToken stopping) =>
        ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom(camera.Name, zoom, seconds), stopping)
            .WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();

    private static void ShowLogo(string? file, TimeSpan seconds, OrbPriority priority, CancellationToken stopping) =>
        Show(new OrbLogo(file), seconds, priority, stopping);

    private static void ShowFlip(string? front, string? back, TimeSpan seconds, OrbPriority priority, CancellationToken stopping) =>
        Show(new OrbLogoFlip(new OrbLogo(front), new OrbLogo(back)), seconds, priority, stopping);

    private static void ShowText(string text, OrbFont font, OrbWeight weight, OrbSolidColour? colour, OrbGradient? gradient, TimeSpan seconds, OrbPriority priority, CancellationToken stopping) =>
        Show(new OrbText(text, font) { Weight = weight, Colour = (OrbColour?)gradient ?? colour }, seconds, priority, stopping);

    private static void ShowImage(string file, TimeSpan seconds, OrbPriority priority, CancellationToken stopping) =>
        Show(new OrbImage(file), seconds, priority, stopping);

    // Ends every showing the script asked for that has not ended, unless the run is stopping.
    private static void Clear(CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        ServiceLookup.Get<OrbShowings>().Clear();
    }

    // Asks for the showing and returns once it has finished: Passed unless the orb refused it.
    private static void Show(OrbContent content, TimeSpan seconds, OrbPriority priority, CancellationToken stopping)
    {
        using var showing = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        OrbShowings showings = ServiceLookup.Get<OrbShowings>();
        showings.Open(showing);
        OrbShowingResult? result = null;
        try
        {
            Task<OrbShowingResult> shown = ServiceLookup.Get<IOrbDisplay>().ShowAsync(new OrbShowRequest(content, seconds, priority), showing.Token);
            result = shown.WaitAsync(Timeout.InfiniteTimeSpan, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();
        }
        finally
        {
            // A step the run's stop interrupts cancels its showing itself before the source is released: the stop's
            // callbacks run newest first, so the wait can end, and the step release the linked source, before the stop
            // reaches it.
            if (result is null)
            {
                showings.Cancel(showing);
            }
            else
            {
                showings.Close(showing);
            }
        }

        if (result.End == OrbShowingEnd.Refused)
        {
            throw new ScriptStepException($"The orb refused it: {result.Reason}");
        }
    }
}
