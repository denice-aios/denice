// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>The run as a whole: its state and its stage, a short line saying what it is doing now.</summary>
/// <param name="State">The run's state.</param>
/// <param name="Stage">The run's stage.</param>
public sealed record RunStatus(StepState State, string Stage);
