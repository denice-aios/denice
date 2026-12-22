// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// Production as a container: the two lifetimes, the startup check that names every problem with the chain that needed it,
/// cycles, the lock after startup, starting once (as the app or for tests, never both), answering nothing before it starts,
/// and where a test layer may begin on it. As Landorphan's tests drive an isolated container, each test builds an isolated
/// production layer (<see cref="Layer.TestHookCreateIsolatedLayer()"/>) and starts it as the locator starts production;
/// no second locator is made.
/// </summary>
public sealed class LookupTests
{
    /// <summary>A service the startup check cannot build: its factory needs <see cref="IReportSource"/>.</summary>
    private interface IReport
    {
    }

    /// <summary>The service <see cref="IReport"/>'s factory needs, never registered.</summary>
    private interface IReportSource
    {
        IReport Make();
    }

    [Fact]
    public void Shared_IsBuiltOnceAtStartup_AndTheSameInstanceIsReturnedEveryTime()
    {
        var counter = new Counter();

        Layer production = Production(r => r.Shared<IDep>(_ => counter.Made(new Dep("one"))));

        Assert.Equal(1, counter.Count);
        Assert.Same(Answer<IDep>(production), Answer<IDep>(production));
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public void Each_IsBuiltNewOnEveryGet()
    {
        var counter = new Counter();
        Layer production = Production(r => r.Each<IDep>(_ => counter.Made(new Dep("each"))));

        IDep first = Answer<IDep>(production);
        IDep second = Answer<IDep>(production);

        Assert.NotSame(first, second);
        Assert.Equal(3, counter.Count); // once by the startup check, once per Get
    }

    [Fact]
    public void StartupCheck_DisposesTheEachItBuilt_ButKeepsTheShared()
    {
        using var each = new DisposableDep();
        using var shared = new DisposableDep();

        Layer production = Production(r =>
        {
            r.Each<IDep>(_ => each);
            r.Shared<DisposableDep>(_ => shared);
        });

        Assert.Equal(1, each.Disposals);
        Assert.Equal(0, shared.Disposals);
        Assert.Same(shared, Answer<DisposableDep>(production));
    }

    [Fact]
    public void Factories_GetWhatTheyNeedThroughTheResolver()
    {
        Layer production = Production(r =>
        {
            r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
            r.Each<IConsumer>(l => new Consumer(l.Get<IDep>()));
            r.Shared<IDep>(_ => new Dep("real"));
        });

        ITop top = Answer<ITop>(production);

        Assert.Equal("real", top.Consumer.Dep.Name);
        Assert.Same(top, Answer<ITop>(production));
        Assert.NotSame(top.Consumer, Answer<IConsumer>(production));
        Assert.Same(Answer<IDep>(production), Answer<IConsumer>(production).Dep);
    }

    [Fact]
    public void Startup_NamesEveryMissingService_WithTheChainThatNeededIt()
    {
        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => Production(r =>
        {
            r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
            r.Shared<IConsumer>(l => new Consumer(l.Get<IDep>()));
            r.Each<IReport>(l => l.Get<IReportSource>().Make());
        }));

        Assert.Equal(
            [
                "IDep: not registered (needed by IConsumer <- ITop)",
                "IDep: not registered (needed by IConsumer)",
                "IReportSource: not registered (needed by IReport)",
            ],
            failure.Problems);
        Assert.Contains("IDep: not registered (needed by IConsumer <- ITop)", failure.Message, StringComparison.Ordinal);
        Assert.Null(failure.InnerException);
    }

    [Fact]
    public void Startup_NamesACycle_FromWhereItStarts()
    {
        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => Production(r =>
        {
            r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
            r.Shared<IConsumer>(l => new Consumer(l.Get<IDep>()));
            r.Each<IDep>(l => l.Get<IConsumer>().Dep);
        }));

        Assert.Equal(
            [
                "IConsumer: cycle IConsumer -> IDep -> IConsumer",
                "IConsumer: cycle IConsumer -> IDep -> IConsumer",
                "IDep: cycle IDep -> IConsumer -> IDep",
            ],
            failure.Problems);
    }

    [Fact]
    public void Startup_NamesAFactoryThatThrew_AndKeepsWhatItThrew()
    {
        var boom = new InvalidOperationException("boom");

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => Production(r =>
        {
            r.Shared<IConsumer>(l => new Consumer(l.Get<IDep>()));
            r.Shared<IDep>(_ => throw boom);
        }));

        Assert.Equal(
            [
                "IDep: its factory threw InvalidOperationException: boom (needed by IConsumer)",
                "IDep: its factory threw InvalidOperationException: boom",
            ],
            failure.Problems);
        AggregateException causes = Assert.IsType<AggregateException>(failure.InnerException);
        Assert.Equal([boom, boom], causes.InnerExceptions);
    }

    [Fact]
    public void Startup_NamesAFactoryThatReturnedNull()
    {
        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(
            () => Production(r => r.Shared<IDep>(_ => null!)));

        Assert.Equal(["IDep: its factory returned null"], failure.Problems);
    }

    [Fact]
    public void Startup_NamesATypeRegisteredTwice_AndTheLookupsOwnTypes()
    {
        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => Production(r =>
        {
            r.Shared<IDep>(_ => new Dep("first"));
            r.Each<IDep>(_ => new Dep("second"));
            r.Shared<Resolver>(l => l);
            r.Shared<Registrar>(_ => r);
        }));

        Assert.Equal(
            [
                "IDep: registered twice in one layer",
                "Resolver: the lookup's own types cannot be registered",
                "Registrar: the lookup's own types cannot be registered",
            ],
            failure.Problems);
    }

    [Fact]
    public void Production_IsLockedOnceStartupReturns()
    {
        Registrar? kept = null;
        Layer production = Production(r => kept = r);

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => kept!.Shared<IDep>(_ => new Dep("late")));

        Assert.StartsWith("IDep: registered after ServiceLookup.Start returned", failure.Message, StringComparison.Ordinal);
        Assert.Throws<ServiceRegistrationException>(() => Answer<IDep>(production));
    }

    [Fact]
    public void Get_OfAServiceNobodyRegistered_NamesIt()
    {
        Layer production = Production(_ => { });

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => Answer<ITop>(production));

        Assert.Equal(["ITop: not registered"], failure.Problems);
    }

    [Fact]
    public void AResolverKeptPastItsFactory_CannotBeUsedLater()
    {
        Resolver? kept = null;
        _ = Production(r =>
        {
            r.Shared<IDep>(_ => new Dep("real"));
            r.Shared<ITop>(l =>
            {
                kept = l;
                return new Top(new Consumer(l.Get<IDep>()));
            });
        });

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => kept!.Get<IDep>());

        Assert.StartsWith("IDep: asked for through a resolver whose factory has returned", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_RunsOnce_AndProductionAnswersOnlyOnceStarted()
    {
        Layer production = Layer.TestHookCreateIsolatedLayer();
        InvalidOperationException early = Assert.Throws<InvalidOperationException>(() => Answer<IDep>(production));
        production.Start(r => r.Shared<IDep>(_ => new Dep("first")));

        InvalidOperationException again = Assert.Throws<InvalidOperationException>(
            () => production.Start(r => r.Shared<IDep>(_ => new Dep("second"))));

        Assert.StartsWith("ServiceLookup.Start has not completed", early.Message, StringComparison.Ordinal);
        Assert.Contains("already called", again.Message, StringComparison.Ordinal);
        Assert.Equal("first", Answer<IDep>(production).Name);
    }

    [Fact]
    public void Get_BeforeStart_SaysToCallStart()
    {
        Layer production = Layer.TestHookCreateIsolatedLayer();

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => Answer<IDep>(production));

        Assert.StartsWith("ServiceLookup.Start has not completed", failure.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => production.All(typeof(IDep)));
    }

    [Fact]
    public void AProcessTheAppStarted_CannotRunTests_AndProductionForTestsStartsOnce()
    {
        Layer app = Production(r => r.Shared<IDep>(_ => new Dep("app")));

        Assert.Throws<InvalidOperationException>(() => Layer.TestHookCreateIsolatedLayer(app, fallsThrough: false));
        Assert.Throws<InvalidOperationException>(() => app.StartForTests(_ => { }));

        Layer production = Layer.TestHookCreateIsolatedLayer();
        Assert.True(production.StartForTests(r => r.Shared<IDep>(_ => new Dep("real"))));
        Assert.False(production.StartForTests(r => r.Shared<IDep>(_ => new Dep("second"))));

        Assert.Equal("real", Answer<IDep>(production).Name);
        Assert.Throws<InvalidOperationException>(() => production.Start(_ => { }));
    }

    [Fact]
    public void ATestLayer_CannotBeginOnProductionTheAppStarted_OrFallThroughBeforeProductionStarts()
    {
        // The same for a test layer of one flow of work and one for the whole process: both are a layer on production.
        Layer production = Layer.TestHookCreateIsolatedLayer();

        InvalidOperationException early = Assert.Throws<InvalidOperationException>(
            () => Layer.TestHookCreateIsolatedLayer(production, fallsThrough: true));
        production.Start(r => r.Shared<IDep>(_ => new Dep("app")));
        InvalidOperationException app = Assert.Throws<InvalidOperationException>(
            () => Layer.TestHookCreateIsolatedLayer(production, fallsThrough: false));

        Assert.StartsWith("Production has not started for tests", early.Message, StringComparison.Ordinal);
        Assert.StartsWith("A test layer cannot begin in a process the app started", app.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATestThatFailsWhatItDidNotFake_NeedsNoProduction()
    {
        Layer production = Layer.TestHookCreateIsolatedLayer();
        Layer test = Layer.TestHookCreateIsolatedLayer(production, fallsThrough: false);
        test.Use<IDep>(new Dep("alone"));

        Assert.Equal("alone", Answer<IDep>(test).Name);
        Assert.Throws<ServiceRegistrationException>(() => Answer<ITop>(test));
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Production(null!));
        Assert.Throws<ArgumentNullException>(() => Layer.TestHookCreateIsolatedLayer().StartForTests(null!));
        Assert.Throws<ArgumentNullException>(() => Production(r => r.Shared<IDep>(null!)));
        Assert.Throws<ArgumentNullException>(() => Production(r => r.Each<IDep>(null!)));
        Assert.Throws<ArgumentNullException>(() => Locator().StartForTests(null!));
        Assert.Throws<ArgumentNullException>(() => Locator().StartForTests(_ => { }, null!));
    }
}
