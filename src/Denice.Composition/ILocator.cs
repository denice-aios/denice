// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Every side of a service locator at once, its lookup, its management and its test layers, held by
/// <see cref="ServiceLookup"/> for the process's one locator and handed to the locator's own unit tests for a fresh one
/// (<see cref="ServiceLookup.NewForTests"/>). It adds nothing: the implementation is reached only through these interfaces,
/// never as its own type.
/// </summary>
internal interface ILocator : IServiceLookup, IServiceLookupManager, ITestLayers
{
}
