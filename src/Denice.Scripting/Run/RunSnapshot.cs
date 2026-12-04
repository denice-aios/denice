// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Denice.Abstractions.Contracts;

namespace Denice.Scripting.Run;

/// <summary>
/// A diagnostics run at one moment: the run's own state and stage, and every step. Immutable: each change to the run
/// makes a new snapshot. This is what the Diagnostics screen's runner draws; it reads nothing else.
/// </summary>
/// <param name="State">The run's state, in the same six-state model as its steps.</param>
/// <param name="Stage">What the run is doing, in a short line: the running step's stage, or how the run ended.</param>
/// <param name="Reason">Why the run Failed or Stopped, or <see langword="null"/>.</param>
/// <param name="Steps">Every step, in the order they run.</param>
public sealed record RunSnapshot(StepState State, string Stage, string? Reason, ImmutableArray<StepSnapshot> Steps);
