// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary><c>while</c>: runs its steps while its test holds (<c>Expression.Loop</c> and <c>Break</c>); Stop ends it.</summary>
/// <param name="Line">The 1-based line of <c>while</c>.</param>
/// <param name="Test">The test, true or false.</param>
/// <param name="Do">The steps run each turn.</param>
internal sealed record WhileStep(int Line, ScriptExpression Test, IReadOnlyList<ScriptStep> Do) : ScriptStep(Line)
{
    /// <inheritdoc />
    internal override IEnumerable<IReadOnlyList<ScriptStep>> Bodies => [Do];
}
