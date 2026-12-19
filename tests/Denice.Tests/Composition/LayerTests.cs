// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The layering the test layers will sit on (DI design A.4 rules 1-3 and 5), driven on isolated layers (Layer.TestHookCreateIsolatedLayer, as Landorphan's tests drive an isolated container):
/// a higher layer answers first and falls through to the one below; a factory registered below asks from the layer the
/// request started at; and a shared service is kept in the highest layer that answered one of its needs, so everything
/// built on an overridden service is rebuilt for that layer and nothing built on it leaks below. Also: two threads
/// asking for one shared service get one instance, built once.
/// </summary>
public sealed class LayerTests
{
    private readonly Counter consumers = new();
    private readonly Layer production = Layer.TestHookCreateIsolatedLayer();

    public LayerTests() => _ = production.StartForTests(r =>
    {
        r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
        r.Shared<IConsumer>(l => consumers.Made(new Consumer(l.Get<IDep>())));
        r.Shared<IDep>(_ => new Dep("real"));
    });

    [Fact]
    public void AHigherLayer_AnswersFirst_AndFallsThroughForTheRest()
    {
        var above = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", Answer<IDep>(above).Name);
        Assert.Equal("real", Answer<IDep>(production).Name);
        Assert.Empty(above.Problems);
    }

    [Fact]
    public void AFactoryRegisteredBelow_GetsTheHigherLayersService()
    {
        var above = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", Answer<ITop>(above).Consumer.Dep.Name);
        Assert.Equal("real", Answer<ITop>(production).Consumer.Dep.Name);
    }

    [Fact]
    public void ASharedServiceWithNothingOverridden_IsKeptInProduction_AndSharedByEveryLayer()
    {
        var first = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        var second = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);

        IConsumer fromFirst = Answer<IConsumer>(first);

        Assert.Same(fromFirst, Answer<IConsumer>(second));
        Assert.Same(fromFirst, Answer<IConsumer>(production));
        Assert.Equal(1, consumers.Count);
    }

    [Fact]
    public void ASharedServiceBuiltOnAnOverride_IsKeptInThatLayer_AndNeverLeaksBelow()
    {
        var faked = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        faked.Shared<IDep>(_ => new Dep("fake"));
        var sibling = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);

        IConsumer withFake = Answer<IConsumer>(faked);

        Assert.Same(withFake, Answer<IConsumer>(faked));
        Assert.Equal("real", Answer<IConsumer>(production).Dep.Name);
        Assert.Equal("real", Answer<IConsumer>(sibling).Dep.Name);
        Assert.Equal(2, consumers.Count);
    }

    [Fact]
    public void AServiceKeptBelow_IsRebuiltForALayerThatOverridesOneOfItsNeeds_EvenTwoLevelsDown()
    {
        ITop real = Answer<ITop>(production);
        var faked = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        faked.Shared<IDep>(_ => new Dep("fake"));

        ITop rebuilt = Answer<ITop>(faked);

        Assert.NotSame(real, rebuilt);
        Assert.Equal("fake", rebuilt.Consumer.Dep.Name);
        Assert.Same(real, Answer<ITop>(production));
    }

    [Fact]
    public void AServiceKeptInAMiddleLayer_IsSharedWithTheLayerAbove_WhenThatLayerOverridesNothingItNeeds()
    {
        var middle = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        middle.Shared<IDep>(_ => new Dep("middle"));
        var top = Layer.TestHookCreateIsolatedLayer(middle, fallsThrough: true);
        top.Each<ITop>(l => new Top(l.Get<IConsumer>()));

        IConsumer fromMiddle = Answer<IConsumer>(middle);

        Assert.Same(fromMiddle, Answer<IConsumer>(top));
        Assert.NotSame(Answer<ITop>(top), Answer<ITop>(top));
        Assert.Equal("middle", Answer<ITop>(top).Consumer.Dep.Name);
    }

    [Fact]
    public void TheSameTypeTwiceInOneLayer_IsAProblem_ButOverridingTheLayerBelowIsNot()
    {
        var above = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));
        above.Each<IDep>(_ => new Dep("again"));

        Assert.Equal(["IDep: registered twice in one layer"], above.Problems);
        Assert.Empty(production.Problems);
        Assert.Equal("fake", Answer<IDep>(above).Name);
    }

    [Fact]
    public async Task TwoThreadsAskingForOneSharedService_GetOneInstance_BuiltOnce()
    {
        var builds = new Counter();
        Layer layer = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true);
        layer.Shared<IDep>(_ =>
        {
            Thread.SpinWait(100_000);
            return builds.Made(new Dep("once"));
        });
        using var go = new ManualResetEventSlim();

        Task<IDep>[] askers = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                go.Wait();
                return Answer<IDep>(layer);
            }))
            .ToArray();
        go.Set();
        IDep[] answers = await Task.WhenAll(askers);

        Assert.Equal(1, builds.Count);
        Assert.All(answers, answer => Assert.Same(answers[0], answer));
    }
}
