// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Scripting.Run;

/// <summary>
/// One step of a diagnostics run at one moment. A step inside a loop is a new step each turn, so the same line can
/// appear once per turn; its states are final once reached.
/// </summary>
/// <param name="Line">The script line the step starts on.</param>
/// <param name="Command">The step's command as the runner lists it, such as <c>diagnostics.show card: os</c>.</param>
/// <param name="Turn">The loop turn it belongs to: 1, or the turn of the loop around it.</param>
/// <param name="State">Its state.</param>
/// <param name="Stage">What it is doing (Running) or did (Passed), in a short line; empty while Waiting.</param>
/// <param name="Reason">Why it Failed or Stopped, or <see langword="null"/>.</param>
/// <param name="Started">The clock's timestamp when it started Running, or <see langword="null"/> before then.</param>
/// <param name="Ended">The clock's timestamp when it left Running, or <see langword="null"/> before then.</param>
public sealed record StepSnapshot(int Line, string Command, int Turn, StepState State, string Stage, string? Reason, long? Started = null, long? Ended = null);
