// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// Production as a container: the two lifetimes, the startup check that names every problem with the chain that needed it,
/// cycles, and the lock after startup. As Landorphan's tests drive an isolated container, each test builds an isolated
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
    public void NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Production(null!));
        Assert.Throws<ArgumentNullException>(() => Production(r => r.Shared<IDep>(null!)));
        Assert.Throws<ArgumentNullException>(() => Production(r => r.Each<IDep>(null!)));
        Assert.Throws<ArgumentNullException>(() => Locator().StartForTests(null!));
        Assert.Throws<ArgumentNullException>(() => Locator().StartForTests(_ => { }, null!));
    }
}
