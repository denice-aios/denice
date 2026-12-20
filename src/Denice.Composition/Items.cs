// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// Every item of one type a request reached, as <see cref="IServiceLookup.ResolveAll{T}"/> hands them out: the answer
/// <see cref="Answered{T}"/> remembers for a list of items, its own type so it is never mistaken for a service registered
/// as a list.
/// </summary>
/// <typeparam name="T">The type the items were added as.</typeparam>
/// <param name="All">The items, lowest layer first.</param>
internal sealed record Items<T>(IReadOnlyList<T> All);
