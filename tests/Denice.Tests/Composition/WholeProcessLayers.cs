// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.Tests.Composition;

/// <summary>
/// The tests that put a layer on the whole process: they run alone, after the tests that run side by side, so no other
/// test sees their layer.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WholeProcessLayers
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Whole-process test layers";

    private WholeProcessLayers()
    {
    }
}
