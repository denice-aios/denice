// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary><c>call</c>: runs one action from Denice's closed action list (<c>Expression.Call</c>).</summary>
/// <param name="Line">The 1-based line of <c>call</c>.</param>
/// <param name="Action">The action's name, such as <c>diagnostics.show</c>.</param>
/// <param name="ActionLine">The line of <c>action</c>.</param>
/// <param name="With">The arguments, in the order written.</param>
internal sealed record CallStep(int Line, string Action, int ActionLine, IReadOnlyList<CallArgument> With) : ScriptStep(Line);
