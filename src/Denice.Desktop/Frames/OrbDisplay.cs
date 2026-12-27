// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's display stack's door (<see cref="IOrbDisplay"/>): a showing is checked and its figure made
/// (<see cref="OrbFigures"/>) on the asker's thread, the stack knowing one is being made, then it waits its turn on the stack (<see cref="OrbStack"/>), which the
/// run's frames play (<see cref="OrbStage"/>). One that cannot be shown, or asks for the boot priority, is refused at once,
/// with the reason. Registered once in the desktop's Registration.Register. Thread-safe.
/// </summary>
internal sealed class OrbDisplay : IOrbDisplay
{
    /// <summary>Initializes a new instance of the <see cref="OrbDisplay"/> class: the one door, made only in the desktop's Register method.</summary>
    internal OrbDisplay()
    {
    }

    /// <inheritdoc />
    public Task<OrbShowingResult> ShowAsync(OrbShowRequest request, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        OrbStack stack = ServiceLookup.Get<OrbStack>();
        long id = stack.Ask();
        string? refusal = request switch
        {
            { Priority: OrbPriority.Boot } => "the boot priority is the boot show's alone",
            { Priority: not (OrbPriority.Ambient or OrbPriority.Normal or OrbPriority.Alert) } => "the priority is not one the orb has",
            { Hold.Ticks: < 0 } => "the hold is less than nothing",
            _ => null,
        };
        if (refusal is not null)
        {
            return Refuse(id, request, refusal);
        }

        stack.Making();
        try
        {
            OrbFigure? figure = Made(request.Content, out string? why);
            if (figure == null)
            {
                return Refuse(id, request, why!);
            }

            // The figure goes with its showing to the stack, which owns it while it waits.
            OrbShowing showing = OrbShowing.Create(id, request, figure);
            stack.Add(showing, cancel);
            return showing.Ended;
        }
        finally
        {
            stack.Made();
        }
    }

    // The showing's figure, its caller's; or null and why when it cannot be made.
    private static OrbFigure? Made(OrbContent content, out string? why)
    {
        try
        {
            why = null;
            return OrbFigures.Of(content);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            why = error.Message;
            return null;
        }
    }

    private static Task<OrbShowingResult> Refuse(long id, OrbShowRequest request, string reason) =>
        Task.FromResult(OrbShowing.Create(id, request, figure: null).Finish(OrbShowingEnd.Refused, TimeSpan.Zero, reason));
}
