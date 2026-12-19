// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// Many items of one type (settings-registered-like-services, test-layers-add): <see cref="Registrar.Add{T}"/> adds an
/// item while registering, and <see cref="Resolver.All{T}"/> hands out production's items, then each test layer's on top,
/// each in the order they were added, the same object once. Production locks at start as before; a shared service built
/// from a layer's items is kept on that layer, so nothing built from a test's items leaks below it.
/// </summary>
public sealed class AllTests
{
    private readonly ILocator lookup = ServiceLookup.NewForTests();

    [Fact]
    public void All_HandsOutProductionsItems_ThenEachTestLayersOnTop_InTheOrderAdded()
    {
        lookup.StartForTests(r =>
        {
            r.Add<IDep>(new Dep("first"));
            r.Add<IDep>(new Dep("second"));
        });
        Layer outer = lookup.Begin(fallsThrough: true);
        outer.Add<IDep>(new Dep("outer"));
        Layer inner = lookup.Begin(fallsThrough: true);
        inner.Add<IDep>(new Dep("inner"));

        Assert.Equal(["first", "second", "outer", "inner"], Names(lookup.ResolveAll<IDep>()));
        lookup.End(inner);
        Assert.Equal(["first", "second", "outer"], Names(lookup.ResolveAll<IDep>()));
        lookup.End(outer);
        Assert.Equal(["first", "second"], Names(lookup.ResolveAll<IDep>()));
    }

    [Fact]
    public void All_HandsBackTheListItAlreadyMade_UntilARegistrationChanges_AndSeesATestLayersAddAndEnd()
    {
        lookup.StartForTests(r => r.Add<IDep>(new Dep("production")));
        IReadOnlyList<IDep> production = lookup.ResolveAll<IDep>();
        Assert.Same(production, lookup.ResolveAll<IDep>());

        Layer test = lookup.Begin(fallsThrough: true);
        IReadOnlyList<IDep> before = lookup.ResolveAll<IDep>();
        Assert.Equal(["production"], Names(before));
        Assert.Same(before, lookup.ResolveAll<IDep>());
        test.Add<IDep>(new Dep("test"));
        IReadOnlyList<IDep> added = lookup.ResolveAll<IDep>();
        Assert.NotSame(before, added);
        Assert.Equal(["production", "test"], Names(added));
        Assert.Same(added, lookup.ResolveAll<IDep>());

        lookup.End(test);
        Assert.Equal(["production"], Names(lookup.ResolveAll<IDep>()));
        Assert.Throws<InvalidOperationException>(() => test.Add<IDep>(new Dep("late")));
    }

    [Fact]
    public void All_OfATypeNothingAdded_IsEmpty_AndALayerThatDoesNotFallThrough_SeesOnlyItsOwn()
    {
        lookup.StartForTests(r => r.Add<IDep>(new Dep("production")));
        Layer own = lookup.Begin(fallsThrough: false);

        Assert.Empty(lookup.ResolveAll<IConsumer>());
        Assert.Empty(lookup.ResolveAll<IDep>());
        own.Add<IDep>(new Dep("own"));
        Assert.Equal(["own"], Names(lookup.ResolveAll<IDep>()));
        lookup.End(own);
    }

    [Fact]
    public void TheSameObjectAddedTwice_CountsOnce()
    {
        var dep = new Dep("once");
        lookup.StartForTests(r =>
        {
            r.Add<IDep>(dep);
            r.Add<IDep>(dep);
        });
        Layer test = lookup.Begin(fallsThrough: true);
        test.Add<IDep>(dep);

        Assert.Same(dep, Assert.Single(lookup.ResolveAll<IDep>()));
        lookup.End(test);
    }

    [Fact]
    public void Add_AfterProductionStarted_OrOnAnEndedLayer_IsRefused()
    {
        lookup.StartForTests(_ => { });
        Layer test = lookup.Begin(fallsThrough: true);
        lookup.End(test);

        Assert.Throws<ArgumentNullException>(() => test.Add<IDep>(null!));
        InvalidOperationException ended = Assert.Throws<InvalidOperationException>(() => test.Add<IDep>(new Dep("late")));
        Assert.Contains("test layer that has ended", ended.Message, StringComparison.Ordinal);

        var app = ServiceLookup.NewForTests();
        Registrar? kept = null;
        _ = app.Start(r => kept = r);
        InvalidOperationException locked = Assert.Throws<InvalidOperationException>(() => kept!.Add<IDep>(new Dep("late")));
        Assert.Contains("production is locked", locked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASharedServiceBuiltFromItems_IsKeptOnTheHighestLayerThatAddedOne()
    {
        var built = new Counter();
        lookup.StartForTests(r =>
        {
            r.Add<IDep>(new Dep("production"));
            r.Shared<IConsumer>(l => built.Made(new Consumer(new Dep(string.Join("+", Names(l.All<IDep>()))))));
        });
        IConsumer production = lookup.Resolve<IConsumer>();
        Layer plain = lookup.Begin(fallsThrough: true);

        Assert.Same(production, lookup.Resolve<IConsumer>());
        lookup.End(plain);

        Layer adding = lookup.Begin(fallsThrough: true);
        adding.Add<IDep>(new Dep("test"));
        Assert.Equal("production+test", lookup.Resolve<IConsumer>().Dep.Name);
        lookup.End(adding);

        Assert.Same(production, lookup.Resolve<IConsumer>());
        Assert.Equal("production", production.Dep.Name);
        Assert.Equal(2, built.Count);
    }

    [Fact]
    public void TheTestProcessesOwnLayer_SitsUnderEveryTestLayer_ButNotUnderTheRealLayers()
    {
        lookup.StartForTests(r => r.Shared<IDep>(_ => new Dep("real")), process => process.Shared<IDep>(_ => new Dep("process")));

        Assert.Equal("process", lookup.Resolve<IDep>().Name);
        Assert.Equal("real", lookup.Production<IDep>().Name);
        Layer test = lookup.Begin(fallsThrough: true);
        Assert.Equal("process", lookup.Resolve<IDep>().Name);
        lookup.End(test);
        Layer real = lookup.BeginReal();
        Assert.Equal("real", lookup.Resolve<IDep>().Name);
        lookup.End(real);
        Layer whole = lookup.BeginForProcess(fallsThrough: true);
        Assert.Equal("real", lookup.Resolve<IDep>().Name);
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: true));
        lookup.End(whole);
        Assert.Equal("process", lookup.Resolve<IDep>().Name);
        Assert.Throws<ArgumentNullException>(() => lookup.StartForTests(_ => { }, null!));
    }

    private static List<string> Names(IEnumerable<IDep> deps) => [.. deps.Select(dep => dep.Name)];
}
