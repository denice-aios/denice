// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Denice.Abstractions.Contracts;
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
        using (TestLayer t = TestLookup.Begin(Unfaked.Production))
        {
            production = ServiceLookup.All<ISettingsProvider>().Count;
            ISettingsProvider mine = Settings.SettingsProviderStub.Create("mine");
            t.Add(mine);

            ServiceLookup.All<ISettingsProvider>().Should().HaveCount(production + 1).And.EndWith(mine);
        }

        using TestLayer again = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.All<ISettingsProvider>().Should().HaveCount(production);
        ServiceLookup.All<ISettingsProvider>().Select(provider => provider.Id.Value).Should().NotContain("mine");
    }
}
