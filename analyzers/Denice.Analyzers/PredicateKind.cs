// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// What a null check at a branch is known to evaluate to (DN0109), from what is known about the checked reference.
/// </summary>
internal enum PredicateKind
{
    /// <summary>Either outcome is possible.</summary>
    Unknown,

    /// <summary>The check is always true.</summary>
    AlwaysTrue,

    /// <summary>The check is always false.</summary>
    AlwaysFalse,
}
