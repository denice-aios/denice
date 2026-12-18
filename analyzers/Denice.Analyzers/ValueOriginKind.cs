// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>The kinds of <see cref="ValueOrigin"/>.</summary>
internal enum ValueOriginKind
{
    /// <summary>The holder made the value: a creation, a call, or an <c>out</c> argument a call filled.</summary>
    Created,

    /// <summary>The holder was given the value through an <c>[Owned]</c> parameter.</summary>
    OwnedParameter,

    /// <summary>The value was handed in: a parameter that is not <c>[Owned]</c>, another object's member, or a write
    /// another type made.</summary>
    Handed,
}
