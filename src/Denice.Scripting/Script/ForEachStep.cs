// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary><c>for-each</c>: runs its steps once per item of a list (<c>Expression.Loop</c> and <c>Break</c>).</summary>
/// <param name="Line">The 1-based line of <c>for-each</c>.</param>
/// <param name="In">The list.</param>
/// <param name="As">The item's variable name (<c>Expression.Variable</c>).</param>
/// <param name="AsLine">The line of <c>as</c>.</param>
/// <param name="Do">The steps run for each item.</param>
internal sealed record ForEachStep(int Line, ScriptExpression In, string As, int AsLine, IReadOnlyList<ScriptStep> Do) : ScriptStep(Line)
{
    /// <inheritdoc />
    internal override IEnumerable<IReadOnlyList<ScriptStep>> Bodies => [Do];
}
