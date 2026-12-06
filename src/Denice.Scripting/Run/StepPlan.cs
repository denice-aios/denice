// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;

namespace Denice.Scripting.Run;

/// <summary>
/// One step of a script as the built tree knows it: its line, its command, its stage lines, and the steps inside it.
/// Each run makes the step's records from its plan: one per turn it runs.
/// </summary>
internal sealed class StepPlan
{
    /// <summary>Initializes a new instance of the <see cref="StepPlan"/> class.</summary>
    /// <param name="line">The script line the step starts on.</param>
    /// <param name="command">The step's command as the runner lists it.</param>
    /// <param name="words">The step's stage lines.</param>
    /// <param name="children">The steps inside it, in script order.</param>
    internal StepPlan(int line, string command, StepWords words, IReadOnlyList<StepPlan> children)
    {
        Line = line;
        Command = command;
        Words = words;
        Children = children;
    }

    /// <summary>Gets the script line the step starts on.</summary>
    internal int Line { get; }

    /// <summary>Gets the step's command as the runner lists it.</summary>
    internal string Command { get; }

    /// <summary>Gets the step's stage lines.</summary>
    internal StepWords Words { get; }

    /// <summary>Gets the steps inside it, in script order.</summary>
    internal IReadOnlyList<StepPlan> Children { get; }

    /// <summary>Lists steps and every step inside them, each before the steps inside it, in script order.</summary>
    /// <param name="plans">The steps.</param>
    /// <returns>The steps and their descendants.</returns>
    internal static IEnumerable<StepPlan> InScriptOrder(IEnumerable<StepPlan> plans) =>
        plans.SelectMany(plan => InScriptOrder(plan.Children).Prepend(plan));
}
