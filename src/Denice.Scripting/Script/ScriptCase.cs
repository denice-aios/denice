// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary>One case of a <c>switch</c> (<c>Expression.SwitchCase</c>).</summary>
/// <param name="Line">The 1-based line of the case.</param>
/// <param name="Match">The literals that choose this case.</param>
/// <param name="Do">The case's steps.</param>
internal sealed record ScriptCase(int Line, IReadOnlyList<LiteralExpression> Match, IReadOnlyList<ScriptStep> Do);
