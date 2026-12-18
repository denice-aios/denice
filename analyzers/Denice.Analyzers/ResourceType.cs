// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>A class the Resource rule (DN0114) makes a Resource: what it owns, and whether it is disposable.</summary>
internal sealed class ResourceType
{
    /// <summary>Initializes a new instance of the <see cref="ResourceType"/> class.</summary>
    /// <param name="type">The class.</param>
    /// <param name="owned">What it owns, each with why, as the report names it.</param>
    /// <param name="isDisposable">Whether it is disposable.</param>
    public ResourceType(INamedTypeSymbol type, IReadOnlyList<string> owned, bool isDisposable)
    {
        Type = type;
        Owned = owned;
        IsDisposable = isDisposable;
    }

    /// <summary>Gets the class.</summary>
    public INamedTypeSymbol Type { get; }

    /// <summary>Gets what it owns, each with why.</summary>
    public IReadOnlyList<string> Owned { get; }

    /// <summary>Gets a value indicating whether it is disposable.</summary>
    public bool IsDisposable { get; }
}
