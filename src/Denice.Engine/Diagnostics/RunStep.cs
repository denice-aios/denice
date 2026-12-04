// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>One step of a diagnostics run, as the runner panel lists it.</summary>
/// <param name="Line">The script line the step comes from.</param>
/// <param name="Command">The command, as the script writes it.</param>
/// <param name="State">The step's state.</param>
/// <param name="Stage">What the step is doing now, or what it did.</param>
/// <param name="Reason">Why the step failed or stopped; null otherwise.</param>
public sealed record RunStep(int Line, string Command, StepState State, string Stage, string? Reason = null);
