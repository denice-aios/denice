// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// The service locator's lookup, named as Landorphan's <c>IIocServiceLocator</c> names it: the only way any code gets a
/// service. Every call answers from the current layer at the point of use; hold what it hands back only in a local
/// variable, never in a field or a static, so a swapped registration reaches the code on its next call. The process's one
/// locator is <see cref="ServiceLookup.Instance"/>, and <see cref="ServiceLookup.Get{T}"/> and
/// <see cref="ServiceLookup.All{T}"/> forward to its <see cref="Resolve{T}"/> and <see cref="ResolveAll{T}"/>. Starting the
/// locator is not here: that is <see cref="IServiceLookupManager"/>'s.
/// </summary>
public interface IServiceLookup
{
    /// <summary>
    /// Gets a service from the current layer, at the point of use. A shared service already handed out is handed back
    /// with no lock and nothing allocated.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <returns>The service.</returns>
    /// <exception cref="InvalidOperationException">The locator has not been started.</exception>
    /// <exception cref="ServiceRegistrationException">
    /// The service, or something it needs, is not registered, needs itself, or failed to build.
    /// </exception>
    T Resolve<T>()
        where T : class;

    /// <summary>
    /// Gets every item added for a type with <see cref="Registrar.Add{T}"/>, from the current layer, at the point of use:
    /// production's first, then each test layer's on top, each in the order it was added.
    /// </summary>
    /// <typeparam name="T">The type the items were added as.</typeparam>
    /// <returns>The items; empty when none were added.</returns>
    /// <exception cref="InvalidOperationException">The locator has not been started.</exception>
    IReadOnlyList<T> ResolveAll<T>()
        where T : class;
}
