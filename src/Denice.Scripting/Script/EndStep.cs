// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>
/// <c>end</c>: ends the run (<c>Expression.Return</c> to the run's exit label); the run's finally stops the recording.
/// </summary>
/// <param name="Line">The 1-based line of <c>end</c>.</param>
internal sealed record EndStep(int Line) : ScriptStep(Line);
