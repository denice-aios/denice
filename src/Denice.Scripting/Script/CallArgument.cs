// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Scripting.Values;

namespace Denice.Scripting.Script;

/// <summary>
/// One argument of a <c>call</c>, such as <c>card: os</c>: a literal (<c>Expression.Constant</c>), which may be a list or
/// a record of literals, read as data.
/// </summary>
/// <param name="Line">The 1-based line of the argument.</param>
/// <param name="Name">The argument's name.</param>
/// <param name="Value">The argument's literal value.</param>
/// <param name="Lines">
/// The line of the argument and of each part of it, by its YAML path: <c>segments</c>, <c>segments[0]</c>,
/// <c>segments[0].name</c>.
/// </param>
internal sealed record CallArgument(int Line, string Name, ScriptValue Value, IReadOnlyDictionary<string, int> Lines);
