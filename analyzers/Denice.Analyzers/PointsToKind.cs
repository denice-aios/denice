// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// What kind of <see cref="PointsTo"/> value a reference has (DN0109), ordered as CA2000's points-to domain orders them.
/// </summary>
internal enum PointsToKind
{
    /// <summary>A value on a path a null check rules out.</summary>
    Invalid,

    /// <summary>A reference not yet assigned.</summary>
    Undefined,

    /// <summary>A reference to one of a known set of objects.</summary>
    Known,

    /// <summary>The l-values an l-value flow capture names.</summary>
    Captures,

    /// <summary>An unknown reference known to be null.</summary>
    UnknownNull,

    /// <summary>An unknown reference known not to be null.</summary>
    UnknownNotNull,

    /// <summary>An unknown reference.</summary>
    Unknown,
}
