// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// The resolver one factory is handed. It records what the factory needs and works only while the factory runs, so a
/// class that keeps it cannot use it later as a private service locator.
/// </summary>
internal sealed class Scope : Resolver
{
    private readonly Resolution resolution;
    private readonly HashSet<Type> needs = [];
    private bool closed;

    /// <summary>
    /// Initializes a new instance of the <see cref="Scope"/> class.
    /// </summary>
    /// <param name="resolution">The request the factory runs in.</param>
    internal Scope(Resolution resolution) => this.resolution = resolution;

    /// <summary>
    /// Gets every service type the factory needed, directly or through others.
    /// </summary>
    internal IReadOnlySet<Type> Needs => needs;

    /// <summary>
    /// Ends the factory's use of this resolver.
    /// </summary>
    internal void Close() => closed = true;

    /// <inheritdoc />
    protected override object Resolve(Type type)
    {
        ThrowIfClosed(type);
        return resolution.Resolve(type, needs);
    }

    /// <inheritdoc />
    protected override IReadOnlyList<object> ResolveAll(Type type)
    {
        ThrowIfClosed(type);
        return resolution.ResolveAll(type, needs);
    }

    private void ThrowIfClosed(Type type)
    {
        if (closed)
        {
            throw new InvalidOperationException(
                Problem.About(type, "asked for through a resolver whose factory has returned; call ServiceLookup.Get where the service is used instead"));
        }
    }
}
