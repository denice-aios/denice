// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// Many items of one type (settings-registered-like-services, test-layers-add): <see cref="Registrar.Add{T}"/> adds an
/// item while registering, and <see cref="IServiceLookup.ResolveAll{T}"/> hands out the lowest layer's items, then each
/// test layer's on top, each in the order they were added, the same object once. Production locks at start; a shared
/// service built from a layer's items is kept on that layer, so nothing built from a test's items leaks below it. Every
/// test works on the one real locator through <see cref="ServiceLookup.All{T}"/>, with a test layer that adds the items
/// standing in for production's, except the lock at start, which is the container's and is shown on an isolated layer.
/// </summary>
public sealed class AllTests
{
    private readonly ITestLayers lookup = Locator();

    [Fact]
    public void All_HandsOutTheLowerLayersItems_ThenEachTestLayersOnTop_InTheOrderAdded()
    {
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Register(r =>
        {
            r.Add<IDep>(new Dep("first"));
            r.Add<IDep>(new Dep("second"));
        });
        Layer outer = lookup.Begin(fallsThrough: true);
        outer.Add<IDep>(new Dep("outer"));
        Layer inner = lookup.Begin(fallsThrough: true);
        inner.Add<IDep>(new Dep("inner"));

        Assert.Equal(["first", "second", "outer", "inner"], Names(ServiceLookup.All<IDep>()));
        lookup.End(inner);
        Assert.Equal(["first", "second", "outer"], Names(ServiceLookup.All<IDep>()));
        lookup.End(outer);
        Assert.Equal(["first", "second"], Names(ServiceLookup.All<IDep>()));
    }

    [Fact]
    public void All_HandsBackTheListItAlreadyMade_UntilARegistrationChanges_AndSeesATestLayersAddAndEnd()
    {
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Add<IDep>(new Dep("production"));
        IReadOnlyList<IDep> lower = ServiceLookup.All<IDep>();
        Assert.Same(lower, ServiceLookup.All<IDep>());

        Layer test = lookup.Begin(fallsThrough: true);
        IReadOnlyList<IDep> before = ServiceLookup.All<IDep>();
        Assert.Equal(["production"], Names(before));
        Assert.Same(before, ServiceLookup.All<IDep>());
        test.Add<IDep>(new Dep("test"));
        IReadOnlyList<IDep> added = ServiceLookup.All<IDep>();
        Assert.NotSame(before, added);
        Assert.Equal(["production", "test"], Names(added));
        Assert.Same(added, ServiceLookup.All<IDep>());

        lookup.End(test);
        Assert.Equal(["production"], Names(ServiceLookup.All<IDep>()));
        Assert.Throws<InvalidOperationException>(() => test.Add<IDep>(new Dep("late")));
    }

    [Fact]
    public void All_OfATypeNothingAdded_IsEmpty_AndALayerThatDoesNotFallThrough_SeesOnlyItsOwn()
    {
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Add<IDep>(new Dep("production"));
        Layer own = lookup.Begin(fallsThrough: false);

        Assert.Empty(ServiceLookup.All<IConsumer>());
        Assert.Empty(ServiceLookup.All<IDep>());
        own.Add<IDep>(new Dep("own"));
        Assert.Equal(["own"], Names(ServiceLookup.All<IDep>()));
        lookup.End(own);
    }

    [Fact]
    public void TheSameObjectAddedTwice_CountsOnce()
    {
        var dep = new Dep("once");
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Add<IDep>(dep).Add<IDep>(dep);
        Layer test = lookup.Begin(fallsThrough: true);
        test.Add<IDep>(dep);

        Assert.Same(dep, Assert.Single(ServiceLookup.All<IDep>()));
        lookup.End(test);
    }

    [Fact]
    public void AnEndedLayer_AndProductionAfterStartup_RefuseAdd()
    {
        Layer test = lookup.Begin(fallsThrough: true);
        lookup.End(test);

        Assert.Throws<ArgumentNullException>(() => test.Add<IDep>(null!));
        InvalidOperationException ended = Assert.Throws<InvalidOperationException>(() => test.Add<IDep>(new Dep("late")));
        Assert.Contains("test layer that has ended", ended.Message, StringComparison.Ordinal);

        Registrar? kept = null;
        _ = Production(r => kept = r);
        InvalidOperationException locked = Assert.Throws<InvalidOperationException>(() => kept!.Add<IDep>(new Dep("late")));
        Assert.Contains("production is locked", locked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASharedServiceBuiltFromItems_IsKeptOnTheHighestLayerThatAddedOne()
    {
        var built = new Counter();
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Register(r =>
        {
            r.Add<IDep>(new Dep("production"));
            r.Shared<IConsumer>(l => built.Made(new Consumer(new Dep(string.Join("+", Names(l.All<IDep>()))))));
        });
        IConsumer lower = ServiceLookup.Get<IConsumer>();
        Layer plain = lookup.Begin(fallsThrough: true);

        Assert.Same(lower, ServiceLookup.Get<IConsumer>());
        lookup.End(plain);

        Layer adding = lookup.Begin(fallsThrough: true);
        adding.Add<IDep>(new Dep("test"));
        Assert.Equal("production+test", ServiceLookup.Get<IConsumer>().Dep.Name);
        lookup.End(adding);

        Assert.Same(lower, ServiceLookup.Get<IConsumer>());
        Assert.Equal("production", lower.Dep.Name);
        Assert.Equal(2, built.Count);
    }
}
