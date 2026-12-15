// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The kind of <see cref="DisposeState"/> a disposable object has (DN0109), as CA2000 names them.
/// </summary>
internal enum DisposeKind
{
    /// <summary>The object needs no disposing.</summary>
    NotDisposable,

    /// <summary>A null check rules the object out on this path.</summary>
    Invalid,

    /// <summary>The object is not disposed.</summary>
    NotDisposed,

    /// <summary>The object left the method: returned, stored, or handed to an owner.</summary>
    Escaped,

    /// <summary>The object is not disposed on some paths and escaped on the others.</summary>
    NotDisposedOrEscaped,

    /// <summary>The object is disposed.</summary>
    Disposed,

    /// <summary>The object is disposed on some paths only.</summary>
    MaybeDisposed,

    /// <summary>The object's state is unknown.</summary>
    Unknown,
}
