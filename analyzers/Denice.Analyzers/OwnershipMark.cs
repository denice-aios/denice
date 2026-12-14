// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The ownership mark on a parameter (DN0109): <c>[Owned]</c> or <c>[Borrowed]</c> from
/// <c>Denice.Abstractions.Ownership</c>, or none, which leaves CA2000's default.
/// </summary>
internal enum OwnershipMark
{
    /// <summary>No mark: CA2000's default decides.</summary>
    None,

    /// <summary><c>[Owned]</c>: the method that declares the parameter owns what it is given.</summary>
    Owned,

    /// <summary><c>[Borrowed]</c>: the caller keeps what it passes.</summary>
    Borrowed,
}
