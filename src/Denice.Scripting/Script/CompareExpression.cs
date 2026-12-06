// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary><c>{ equal: [ a, b ] }</c>, <c>less</c> or <c>greater</c>: compares two values; true or false.</summary>
/// <param name="Line">The 1-based line it is on.</param>
/// <param name="Kind">The comparison.</param>
/// <param name="Left">The first value.</param>
/// <param name="Right">The second value.</param>
internal sealed record CompareExpression(int Line, CompareKind Kind, ScriptExpression Left, ScriptExpression Right) : ScriptExpression(Line);
