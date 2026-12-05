// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>A value in a script: a literal, a fact, a variable, a comparison or a logic operation.</summary>
/// <param name="Line">The 1-based line it is on.</param>
internal abstract record ScriptExpression(int Line);
