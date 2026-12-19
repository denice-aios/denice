// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Denice.Composition;

/// <summary>
/// What a factory may ask for while it builds something. The resolver a factory is handed works only while that factory
/// runs: kept and used later, it throws, so it can never become a class's private service locator. It is an abstract
/// class whose constructor only this assembly can call, so nothing outside the lookup can implement it.
/// </summary>
public abstract class Resolver
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Resolver"/> class. Only the lookup's own classes derive from it.
    /// </summary>
    private protected Resolver()
    {
    }

    /// <summary>
    /// Gets a registered service.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="ServiceRegistrationException">
    /// The service, or something it needs, is not registered, needs itself, or failed to build.
    /// </exception>
    public T Get<T>()
        where T : class => (T)Resolve(typeof(T));

    /// <summary>
    /// Gets every item added for a type with <see cref="Registrar.Add{T}"/>, in the order they were added: production's
    /// first, then each test layer's on top. The same object added twice is handed out once.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items; empty when none were added.</returns>
    public IReadOnlyList<T> All<T>()
        where T : class => [.. ResolveAll(typeof(T)).Cast<T>()];

    /// <summary>
    /// Resolves every item added for a type.
    /// </summary>
    /// <param name="type">The type the items were added as.</param>
    /// <returns>The items, lowest layer first, each layer's in the order they were added.</returns>
    protected abstract IReadOnlyList<object> ResolveAll(Type type);

    /// <summary>
    /// Resolves a registered service.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <returns>The service, an instance of <paramref name="type"/>.</returns>
    protected abstract object Resolve(Type type);
}
