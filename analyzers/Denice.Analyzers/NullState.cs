// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// What is known about a reference being null at one point of an analyzed method (DN0109).
/// </summary>
internal enum NullState
{
    /// <summary>A path a null check rules out.</summary>
    Invalid,

    /// <summary>Nothing has been assigned yet.</summary>
    Undefined,

    /// <summary>The reference is null.</summary>
    Null,

    /// <summary>The reference is not null.</summary>
    NotNull,

    /// <summary>The reference may be null.</summary>
    MaybeNull,
}
