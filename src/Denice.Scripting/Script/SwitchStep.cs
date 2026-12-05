// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;

namespace Denice.Scripting.Script;

/// <summary>
/// <c>switch</c>: runs the first case whose match holds its value, or <c>default</c> (<c>Expression.Switch</c>). No
/// fall-through; no match and no default runs nothing.
/// </summary>
/// <param name="Line">The 1-based line of <c>switch</c>.</param>
/// <param name="On">The value the cases match.</param>
/// <param name="Cases">The cases, in order.</param>
/// <param name="Default">The steps when no case matches; empty when there is no <c>default</c>.</param>
internal sealed record SwitchStep(int Line, ScriptExpression On, IReadOnlyList<ScriptCase> Cases, IReadOnlyList<ScriptStep> Default) : ScriptStep(Line)
{
    /// <inheritdoc />
    internal override IEnumerable<IReadOnlyList<ScriptStep>> Bodies => Cases.Select(item => item.Do).Append(Default);
}
