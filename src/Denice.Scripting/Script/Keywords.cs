// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>The keyword a script writes for each comparison and logic operation, as messages name them.</summary>
internal static class Keywords
{
    /// <summary>Gets a comparison's keyword.</summary>
    /// <param name="kind">The comparison.</param>
    /// <returns><c>equal</c>, <c>less</c> or <c>greater</c>.</returns>
    internal static string Of(CompareKind kind) => kind switch
    {
        CompareKind.Equal => "equal",
        CompareKind.Less => "less",
        _ => "greater",
    };

    /// <summary>Gets a logic operation's keyword.</summary>
    /// <param name="kind">The operation.</param>
    /// <returns><c>and</c>, <c>or</c> or <c>not</c>.</returns>
    internal static string Of(LogicKind kind) => kind switch
    {
        LogicKind.And => "and",
        LogicKind.Or => "or",
        _ => "not",
    };
}
