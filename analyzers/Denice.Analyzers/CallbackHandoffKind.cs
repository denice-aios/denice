// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// What a native callback does with one of its native values (a parameter or its return), as the callback hand-off report
/// (DN0117) classifies it. The members are ordered from fine to worst, so a value used several ways takes the worst one.
/// </summary>
internal enum CallbackHandoffKind
{
    /// <summary>(a) Used only in P/Invokes and native calls inside the callback, checked, or handed back to native code:
    /// it stays at the boundary.</summary>
    StaysAtBoundary,

    /// <summary>(b) Converted to a managed value (a number, an enum, a string, a managed object) before any hand-off.</summary>
    Converted,

    /// <summary>A use the check cannot classify; the use's detail says why.</summary>
    NotClassified,

    /// <summary>(c) Passed raw to another managed method in the callback's owner class: kept inside the owner, not
    /// converted.</summary>
    KeptInsideOwner,

    /// <summary>(d) Passed raw to a method of another class, an interface, a delegate, a field or a static slot: it leaks
    /// to managed code.</summary>
    LeaksToManagedCode,
}
