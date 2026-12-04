// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Scripting.Run;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// The Diagnostics screen's actions. Tim: "THE first part of the langauge is to show somethign on the diagnostics
/// display.  WE'll have 2 "actions" one to show the OS and one for the Chip." Decided: one show action, called twice,
/// because both cards are one component: <c>diagnostics.show</c> with <c>card: os</c> or <c>card: cpu</c>.
/// </summary>
internal sealed class DiagnosticsActions
{
    /// <summary>
    /// The longest a card's entrance may take before its step fails, measured on the injected clock. The entrance is
    /// an animation of about a second; ten covers a slow machine without leaving a stuck run waiting for long.
    /// </summary>
    internal static readonly TimeSpan ShownLimit = TimeSpan.FromSeconds(10);

    private static readonly ActionParameter Card =
        ActionParameter.Choice("card", ("os", DiagnosticsCard.Os), ("cpu", DiagnosticsCard.Cpu));

    private readonly IDiagnosticsDisplay _display;
    private readonly TimeProvider _clock;

    /// <summary>Initializes a new instance of the <see cref="DiagnosticsActions"/> class.</summary>
    /// <param name="display">The Diagnostics screen.</param>
    /// <param name="clock">The clock the entrance's limit is measured on.</param>
    internal DiagnosticsActions(IDiagnosticsDisplay display, TimeProvider clock)
    {
        _display = display;
        _clock = clock;
    }

    /// <summary>Lists the actions.</summary>
    /// <returns>The actions.</returns>
    internal IEnumerable<ScriptAction> Actions() =>
        [ScriptAction.Of<DiagnosticsCard>("diagnostics.show", Card, Show, WordsFor)];

    // The stage lines the Diagnostics runner shows (diagnostics.js COMMANDS).
    private static StepWords WordsFor(DiagnosticsCard card) => card == DiagnosticsCard.Os
        ? new StepWords("Showing the OS", "The OS is shown")
        : new StepWords("Showing the chip", "The chip is shown");

    // Shows a card and returns once its entrance has ended: Passed when it is shown.
    private void Show(DiagnosticsCard card, CancellationToken stopping)
    {
        Task shown = _display.ShowAsync(card, stopping);
        try
        {
            shown.WaitAsync(ShownLimit, _clock, stopping).GetAwaiter().GetResult();
        }
        catch (TimeoutException timeout)
        {
            throw new ScriptStepException($"The card did not finish showing within {ShownLimit.TotalSeconds:0} seconds.", timeout);
        }
    }
}
