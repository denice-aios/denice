// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Run;

/// <summary>A step's two stage lines: while it runs, and once it has passed.</summary>
/// <param name="Stage">What it is doing while Running, such as <c>Showing the OS</c>.</param>
/// <param name="Done">What it did once Passed, such as <c>The OS is shown</c>.</param>
internal sealed record StepWords(string Stage, string Done);
