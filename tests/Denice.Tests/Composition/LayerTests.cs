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
/// The layering the test layers will sit on (DI design A.4 rules 1-3 and 5), driven through the internal layer directly:
/// a higher layer answers first and falls through to the one below; a factory registered below asks from the layer the
/// request started at; and a shared service is kept in the highest layer that answered one of its needs, so everything
/// built on an overridden service is rebuilt for that layer and nothing built on it leaks below. Also: two threads
/// asking for one shared service get one instance, built once.
/// </summary>
public sealed class LayerTests
{
    private readonly Counter consumers = new();
    private readonly Layer production = new();

    public LayerTests()
    {
        production.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
        production.Shared<IConsumer>(l => consumers.Made(new Consumer(l.Get<IDep>())));
        production.Shared<IDep>(_ => new Dep("real"));
    }

    [Fact]
    public void AHigherLayer_AnswersFirst_AndFallsThroughForTheRest()
    {
        var above = new Layer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", Get<IDep>(above).Name);
        Assert.Equal("real", Get<IDep>(production).Name);
        Assert.Empty(above.Problems);
    }

    [Fact]
    public void AFactoryRegisteredBelow_GetsTheHigherLayersService()
    {
        var above = new Layer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", Get<ITop>(above).Consumer.Dep.Name);
        Assert.Equal("real", Get<ITop>(production).Consumer.Dep.Name);
    }

    [Fact]
    public void ASharedServiceWithNothingOverridden_IsKeptInProduction_AndSharedByEveryLayer()
    {
        var first = new Layer(production, fallsThrough: true);
        var second = new Layer(production, fallsThrough: true);

        IConsumer fromFirst = Get<IConsumer>(first);

        Assert.Same(fromFirst, Get<IConsumer>(second));
        Assert.Same(fromFirst, Get<IConsumer>(production));
        Assert.Equal(1, consumers.Count);
    }

    [Fact]
    public void ASharedServiceBuiltOnAnOverride_IsKeptInThatLayer_AndNeverLeaksBelow()
    {
        var faked = new Layer(production, fallsThrough: true);
        faked.Shared<IDep>(_ => new Dep("fake"));
        var sibling = new Layer(production, fallsThrough: true);

        IConsumer withFake = Get<IConsumer>(faked);

        Assert.Same(withFake, Get<IConsumer>(faked));
        Assert.Equal("real", Get<IConsumer>(production).Dep.Name);
        Assert.Equal("real", Get<IConsumer>(sibling).Dep.Name);
        Assert.Equal(2, consumers.Count);
    }

    [Fact]
    public void AServiceKeptBelow_IsRebuiltForALayerThatOverridesOneOfItsNeeds_EvenTwoLevelsDown()
    {
        ITop real = Get<ITop>(production);
        var faked = new Layer(production, fallsThrough: true);
        faked.Shared<IDep>(_ => new Dep("fake"));

        ITop rebuilt = Get<ITop>(faked);

        Assert.NotSame(real, rebuilt);
        Assert.Equal("fake", rebuilt.Consumer.Dep.Name);
        Assert.Same(real, Get<ITop>(production));
    }

    [Fact]
    public void AServiceKeptInAMiddleLayer_IsSharedWithTheLayerAbove_WhenThatLayerOverridesNothingItNeeds()
    {
        var middle = new Layer(production, fallsThrough: true);
        middle.Shared<IDep>(_ => new Dep("middle"));
        var top = new Layer(middle, fallsThrough: true);
        top.Each<ITop>(l => new Top(l.Get<IConsumer>()));

        IConsumer fromMiddle = Get<IConsumer>(middle);

        Assert.Same(fromMiddle, Get<IConsumer>(top));
        Assert.NotSame(Get<ITop>(top), Get<ITop>(top));
        Assert.Equal("middle", Get<ITop>(top).Consumer.Dep.Name);
    }

    [Fact]
    public void TheSameTypeTwiceInOneLayer_IsAProblem_ButOverridingTheLayerBelowIsNot()
    {
        var above = new Layer(production, fallsThrough: true);
        above.Shared<IDep>(_ => new Dep("fake"));
        above.Each<IDep>(_ => new Dep("again"));

        Assert.Equal(["IDep: registered twice in one layer"], above.Problems);
        Assert.Empty(production.Problems);
        Assert.Equal("fake", Get<IDep>(above).Name);
    }

    [Fact]
    public async Task TwoThreadsAskingForOneSharedService_GetOneInstance_BuiltOnce()
    {
        var builds = new Counter();
        var layer = new Layer();
        layer.Shared<IDep>(_ =>
        {
            Thread.SpinWait(100_000);
            return builds.Made(new Dep("once"));
        });
        layer.Lock();
        using var go = new ManualResetEventSlim();

        Task<IDep>[] askers = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                go.Wait();
                return Get<IDep>(layer);
            }))
            .ToArray();
        go.Set();
        IDep[] answers = await Task.WhenAll(askers);

        Assert.Equal(1, builds.Count);
        Assert.All(answers, answer => Assert.Same(answers[0], answer));
    }

    private static T Get<T>(Layer start)
        where T : class => (T)new Resolution(start).Answer(typeof(T));
}
