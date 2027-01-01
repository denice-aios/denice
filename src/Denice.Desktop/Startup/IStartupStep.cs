// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>
/// One required step of the start: registering it in the start's plan
/// makes its result required, with no default success. It reports current evidence about itself through the handle it is
/// given for each attempt; returning from <see cref="StartAsync"/> does not mark it ready, and nothing it holds can release
/// the start.
/// </summary>
internal interface IStartupStep
{
    /// <summary>Gets the step's name, as the start's waiting text names it when its evidence is missing.</summary>
    string Name { get; }

    /// <summary>
    /// Gets the identity of the evidence that proves the step in the current attempt, in words, as its source wrote it, such
    /// as "gpu process 51429 after 1 loss(es)"; what proves it when no source identifies it, such as "Up, unbound".
    /// </summary>
    string Proof { get; }

    /// <summary>
    /// Gets the type of the evidence source the step is proven by, or <see langword="null"/> when the step is its own evidence:
    /// the plan keeps it with the step's name and type, so a step whose source changes is not the plan's.
    /// </summary>
    Type? Source { get; }

    /// <summary>Starts the step for one attempt of the start.</summary>
    /// <param name="evidence">The step's own evidence handle for this attempt.</param>
    /// <param name="stop">Ends the step's work for this attempt.</param>
    /// <returns>The step's start; its completion proves nothing.</returns>
    Task StartAsync(IStartupEvidence evidence, CancellationToken stop);
}
