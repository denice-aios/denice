// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary>
/// <c>{ var: gpu.software }</c>: reads a for-each item (<c>Expression.Variable</c>), and a member of it when a path
/// follows the name.
/// </summary>
/// <param name="Line">The 1-based line it is on.</param>
/// <param name="Name">The variable's name, such as <c>gpu</c>.</param>
/// <param name="Members">The members read in turn, such as <c>software</c>; empty for the item itself.</param>
internal sealed record VarExpression(int Line, string Name, IReadOnlyList<string> Members) : ScriptExpression(Line);
