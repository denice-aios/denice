// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>One snapshot of a diagnostics run: the run and each of its steps. The runner panel draws only this.</summary>
/// <param name="Run">The run as a whole.</param>
/// <param name="Steps">The steps, in script order.</param>
public sealed record DiagnosticsRun(RunStatus Run, IReadOnlyList<RunStep> Steps);
