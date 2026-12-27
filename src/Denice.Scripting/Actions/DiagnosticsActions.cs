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
/// The Diagnostics screen's actions. Tim: "THE first part of the langauge is to show somethign on the diagnostics
/// display.  WE'll have 2 "actions" one to show the OS and one for the Chip." Decided: one show action, called twice,
/// because both cards are one component: <c>diagnostics.show</c> with <c>card: os</c> or <c>card: cpu</c>. The message
/// card (Tim, 2026-12-06: "We need a dignostics.show: { card: message, message: "Display Graphics System Crash" }") is
/// <c>card: message</c> with its <c>message</c>, which goes only with it. A run starts with Diagnostics closed (Tim):
/// <c>diagnostics.open</c> opens it and <c>diagnostics.close</c> closes it, neither with parameters, and a card shown opens
/// it first when it is closed. The list of its actions is fixed; what each does is the registered service's
/// (<see cref="IDiagnosticsActions"/>), made only in the assembly's Register method, which each step gets from the lookup
/// when it runs, so no compiled script holds the service.
/// </summary>
internal sealed class DiagnosticsActions : IDiagnosticsActions
{
    /// <summary>
    /// The longest a card's entrance may take before its step fails, measured on the lookup's clock. The entrance is
    /// an animation of about a second; ten covers a slow machine without leaving a stuck run waiting for long.
    /// </summary>
    internal static readonly TimeSpan ShownLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest Diagnostics may take to open or close, on the lookup's clock. The screen is ready before the boot show
    /// finishes, and opening is its warm-up and slide, about a second; ten covers a slow machine.
    /// </summary>
    internal static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(10);

    private const string MessageWord = "message";

    private static readonly ActionParameter Card =
        ActionParameter.Choice("card", ("os", DiagnosticsCard.Os), ("cpu", DiagnosticsCard.Cpu), (MessageWord, DiagnosticsCard.Message));

    private static readonly ActionParameter Message =
        ActionParameter.Text(MessageWord, new ParameterCondition(Card.Name, MessageWord, DiagnosticsCard.Message));

    /// <summary>
    /// Initializes a new instance of the <see cref="DiagnosticsActions"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal DiagnosticsActions()
    {
    }

    /// <inheritdoc />
    public void Open(CancellationToken stopping) =>
        Within(ServiceLookup.Get<IDiagnosticsDisplay>().OpenAsync(stopping), $"Diagnostics did not open within {OpenLimit.TotalSeconds:0} seconds.", ServiceLookup.Get<TimeProvider>(), stopping);

    /// <inheritdoc />
    public void Close(CancellationToken stopping) =>
        Within(ServiceLookup.Get<IDiagnosticsDisplay>().CloseAsync(stopping), $"Diagnostics did not close within {OpenLimit.TotalSeconds:0} seconds.", ServiceLookup.Get<TimeProvider>(), stopping);

    /// <inheritdoc />
    public void Show(DiagnosticsCard card, string? message, CancellationToken stopping)
    {
        Task shown = ServiceLookup.Get<IDiagnosticsDisplay>().ShowAsync(card, message, stopping);
        try
        {
            shown.WaitAsync(ShownLimit, ServiceLookup.Get<TimeProvider>(), stopping).GetAwaiter().GetResult();
        }
        catch (TimeoutException timeout)
        {
            throw new ScriptStepException($"The card did not finish showing within {ShownLimit.TotalSeconds:0} seconds.", timeout);
        }
    }

    /// <summary>Lists the actions: each step gets the registered <see cref="IDiagnosticsActions"/> when it runs.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
    [
        ScriptAction.Of<DiagnosticsCard>("diagnostics.show", Card, Message, (card, message, stopping) => ServiceLookup.Get<IDiagnosticsActions>().Show(card, message, stopping), WordsFor),
        ScriptAction.Of("diagnostics.open", stopping => ServiceLookup.Get<IDiagnosticsActions>().Open(stopping), new StepWords("Opening Diagnostics", "Diagnostics is open")),
        ScriptAction.Of("diagnostics.close", stopping => ServiceLookup.Get<IDiagnosticsActions>().Close(stopping), new StepWords("Closing Diagnostics", "Diagnostics is closed")),
    ];

    // The stage lines the Diagnostics runner shows (diagnostics.js COMMANDS; diagnostics-message.html for the message).
    private static StepWords WordsFor(DiagnosticsCard card, string? message) => card switch
    {
        DiagnosticsCard.Os => new StepWords("Showing the OS", "The OS is shown"),
        DiagnosticsCard.Cpu => new StepWords("Showing the chip", "The chip is shown"),
        _ => new StepWords("Showing the message", "The message is shown"),
    };

    // Waits on the clock for the screen to have done it, failing the step with the reason once the limit has passed.
    private static void Within(Task done, string late, TimeProvider clock, CancellationToken stopping)
    {
        try
        {
            done.WaitAsync(OpenLimit, clock, stopping).GetAwaiter().GetResult();
        }
        catch (TimeoutException timeout)
        {
            throw new ScriptStepException(late, timeout);
        }
    }
}
