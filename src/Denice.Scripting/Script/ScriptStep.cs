// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary>One step of a script: one command on its own <c>- </c> line, with the line it starts on.</summary>
/// <param name="Line">The 1-based line of the command's key.</param>
internal abstract record ScriptStep(int Line)
{
    /// <summary>Gets the step lists inside this step (a branch, a case, a loop's body), in script order.</summary>
    internal virtual IEnumerable<IReadOnlyList<ScriptStep>> Bodies => [];
}
