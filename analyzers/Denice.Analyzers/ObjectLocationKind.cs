// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// What kind of object an <see cref="ObjectLocation"/> stands for (DN0109).
/// </summary>
internal enum ObjectLocationKind
{
    /// <summary>The null reference.</summary>
    Null,

    /// <summary>A value with no object: a constant or a value type.</summary>
    None,

    /// <summary>An object made by an operation of the analyzed code.</summary>
    Created,

    /// <summary>A parameter's object on entry, or the method's own instance.</summary>
    Symbol,

    /// <summary>The unknown object a field or property of some instance holds.</summary>
    Member,
}
