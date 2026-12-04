// Copyright (c) Denice.ai. All rights reserved.

using Denice.Scripting.Values;

namespace Denice.Scripting.Script;

/// <summary>One argument of a <c>call</c>, such as <c>card: os</c>: a literal (<c>Expression.Constant</c>).</summary>
/// <param name="Line">The 1-based line of the argument.</param>
/// <param name="Name">The argument's name.</param>
/// <param name="Value">The argument's literal value.</param>
internal sealed record CallArgument(int Line, string Name, ScriptValue Value);
