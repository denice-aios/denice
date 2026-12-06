// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary><c>{ and: [ a, b ] }</c>, <c>or</c> or <c>{ not: a }</c>: true or false values combined.</summary>
/// <param name="Line">The 1-based line it is on.</param>
/// <param name="Kind">The operation.</param>
/// <param name="Operands">Two or more values for <c>and</c> and <c>or</c>; one for <c>not</c>.</param>
internal sealed record LogicExpression(int Line, LogicKind Kind, IReadOnlyList<ScriptExpression> Operands) : ScriptExpression(Line);
