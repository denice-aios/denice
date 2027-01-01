// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Composition;

/// <summary>
/// The process's own lookup hands out items at the point of use (<see cref="ServiceLookup.All{T}"/>), and a test adds its
/// items with the same <c>Add</c> production uses (<see cref="TestLayer.Add{T}"/>), on top of production's.
/// </summary>
public sealed class ServiceLookupAllTests
{
    [Fact]
    public void ATestLayersItems_GoOnTopOfProductions_AndLeaveWithIt()
    {
        int production;
        IShutdownHold mine = new HoldsNothing();
        using (TestLayer t = TestLookup.Begin(Unfaked.Production))
        {
            production = ServiceLookup.All<IShutdownHold>().Count;
            t.Add(mine);

            ServiceLookup.All<IShutdownHold>().Should().HaveCount(production + 1).And.EndWith(mine);
        }

        using TestLayer again = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.All<IShutdownHold>().Should().HaveCount(production).And.NotContain(mine);
    }

    /// <summary>A shutdown hold the test adds as its own item: it keeps nothing.</summary>
    private sealed class HoldsNothing : IShutdownHold
    {
        public string? Keeps(object service) => null;
    }
}
