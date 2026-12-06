// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The managed allocation measurement (StreamRateConverterTests): it runs alone, after the parallel tests, so the runtime's
/// background compiler is not kept busy with their methods while the measured path is promoted to its final tier.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class AllocationMeasurements
{
    /// <summary>The collection name.</summary>
    public const string Name = "Allocation measurements";
}
