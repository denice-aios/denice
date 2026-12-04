// Copyright (c) Denice.ai. All rights reserved.

using Denice.Scripting.Values;

namespace Denice.Scripting.Script;

/// <summary>A literal, such as <c>cpu</c>, <c>4</c>, <c>true</c> or <c>"text"</c> (<c>Expression.Constant</c>).</summary>
/// <param name="Line">The 1-based line it is on.</param>
/// <param name="Value">The value.</param>
internal sealed record LiteralExpression(int Line, ScriptValue Value) : ScriptExpression(Line);
