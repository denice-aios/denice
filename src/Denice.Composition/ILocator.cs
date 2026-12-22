// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Every side of the service locator at once, its lookup, its management and its test layers: how
/// <see cref="ServiceLookup"/> holds the process's one locator. It adds nothing: the implementation is reached only
/// through these interfaces, never as its own type.
/// </summary>
internal interface ILocator : IServiceLookup, IServiceLookupManager, ITestLayers
{
}
