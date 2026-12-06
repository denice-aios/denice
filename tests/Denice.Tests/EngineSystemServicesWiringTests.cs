// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Proves the production registrations (<c>Denice.Engine</c>'s <c>Registration.Register</c>, run by the app's top
/// Register method) wire every owned service to its real adapter: getting each from the lookup on a test layer that falls
/// through to production (<see cref="Unfaked.Production"/>) and driving it through real behavior (distinct GUIDs, a
/// system-clock read, and the real directory separator) asserts the wiring reached the real owners.
/// </summary>
public sealed class EngineSystemServicesWiringTests
{
    [Fact]
    public void Real_RandomOwnerProducesDistinctGuids()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IRandomGenerator random = ServiceLookup.Get<IRandomGenerator>();

        Assert.NotEqual(random.NewGuid(), random.NewGuid());
    }

    [Fact]
    public void Real_ClockOwnerReadsTheSystemTime()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();

        Assert.True(clock.GetUtcNow().Year >= 2020);
    }

    [Fact]
    public void Real_PlatformOwnerExposesTheRealDirectorySeparator()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IPlatformFileSystem platform = ServiceLookup.Get<IPlatformFileSystem>();

        char separator = platform.DirectorySeparator;
        Assert.True(separator is '/' or '\\', $"Unexpected directory separator '{separator}'.");
    }
}
