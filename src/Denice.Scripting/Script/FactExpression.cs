// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary><c>{ fact: os.type }</c>: reads a machine fact (<c>Expression.Call</c>).</summary>
/// <param name="Line">The 1-based line it is on.</param>
/// <param name="Name">The fact's name.</param>
internal sealed record FactExpression(int Line, string Name) : ScriptExpression(Line);
