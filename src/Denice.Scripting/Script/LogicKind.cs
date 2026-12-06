// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>The three logic operations; <c>and</c> and <c>or</c> stop at the first answer that decides.</summary>
internal enum LogicKind
{
    /// <summary><c>and</c> (<c>Expression.AndAlso</c>).</summary>
    And,

    /// <summary><c>or</c> (<c>Expression.OrElse</c>).</summary>
    Or,

    /// <summary><c>not</c> (<c>Expression.Not</c>).</summary>
    Not,
}
