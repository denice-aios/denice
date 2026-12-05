// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary><c>if</c>: runs <c>then</c> or <c>else</c> by its test (<c>Expression.IfThenElse</c>).</summary>
/// <param name="Line">The 1-based line of <c>if</c>.</param>
/// <param name="Test">The test, true or false.</param>
/// <param name="Then">The steps when the test is true.</param>
/// <param name="Else">The steps when it is false; empty when there is no <c>else</c>.</param>
internal sealed record IfStep(int Line, ScriptExpression Test, IReadOnlyList<ScriptStep> Then, IReadOnlyList<ScriptStep> Else) : ScriptStep(Line)
{
    /// <inheritdoc />
    internal override IEnumerable<IReadOnlyList<ScriptStep>> Bodies => [Then, Else];
}
