// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>The three comparisons: "Not equal" is not + equal.</summary>
internal enum CompareKind
{
    /// <summary><c>equal</c> (<c>Expression.Equal</c>).</summary>
    Equal,

    /// <summary><c>less</c> (<c>Expression.LessThan</c>).</summary>
    Less,

    /// <summary><c>greater</c> (<c>Expression.GreaterThan</c>).</summary>
    Greater,
}
