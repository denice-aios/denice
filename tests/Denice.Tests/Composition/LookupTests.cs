// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The production lookup: the two lifetimes, the startup check that names every problem with the chain that needed it,
/// cycles, the lock after startup, starting once, and getting before starting. Each test starts its own lookup.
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
        var lookup = new Lookup();

        Resolver resolver = lookup.Start(r => r.Shared<IDep>(_ => counter.Made(new Dep("one"))));

        Assert.Equal(1, counter.Count);
        Assert.Same(resolver.Get<IDep>(), lookup.Get<IDep>());
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public void Each_IsBuiltNewOnEveryGet()
    {
        var counter = new Counter();
        var lookup = new Lookup();
        lookup.Start(r => r.Each<IDep>(_ => counter.Made(new Dep("each"))));

        IDep first = lookup.Get<IDep>();
        IDep second = lookup.Get<IDep>();

        Assert.NotSame(first, second);
        Assert.Equal(3, counter.Count); // once by the startup check, once per Get
    }

    [Fact]
    public void StartupCheck_DisposesTheEachItBuilt_ButKeepsTheShared()
    {
        using var each = new DisposableDep();
        using var shared = new DisposableDep();
        var lookup = new Lookup();

        lookup.Start(r =>
        {
            r.Each<IDep>(_ => each);
            r.Shared<DisposableDep>(_ => shared);
        });

        Assert.Equal(1, each.Disposals);
        Assert.Equal(0, shared.Disposals);
        Assert.Same(shared, lookup.Get<DisposableDep>());
    }

    [Fact]
    public void Factories_GetWhatTheyNeedThroughTheResolver()
    {
        var lookup = new Lookup();
        lookup.Start(r =>
        {
            r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
            r.Each<IConsumer>(l => new Consumer(l.Get<IDep>()));
            r.Shared<IDep>(_ => new Dep("real"));
        });

        ITop top = lookup.Get<ITop>();

        Assert.Equal("real", top.Consumer.Dep.Name);
        Assert.Same(top, lookup.Get<ITop>());
        Assert.NotSame(top.Consumer, lookup.Get<IConsumer>());
        Assert.Same(lookup.Get<IDep>(), lookup.Get<IConsumer>().Dep);
    }

    [Fact]
    public void Start_NamesEveryMissingService_WithTheChainThatNeededIt()
    {
        var lookup = new Lookup();

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Start(r =>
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
    public void Start_NamesACycle_FromWhereItStarts()
    {
        var lookup = new Lookup();

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Start(r =>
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
    public void Start_NamesAFactoryThatThrew_AndKeepsWhatItThrew()
    {
        var lookup = new Lookup();
        var boom = new InvalidOperationException("boom");

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Start(r =>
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
    public void Start_NamesAFactoryThatReturnedNull()
    {
        var lookup = new Lookup();

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(
            () => lookup.Start(r => r.Shared<IDep>(_ => null!)));

        Assert.Equal(["IDep: its factory returned null"], failure.Problems);
    }

    [Fact]
    public void Start_NamesATypeRegisteredTwice_AndTheLookupsOwnTypes()
    {
        var lookup = new Lookup();

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Start(r =>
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
    public void Production_IsLockedOnceStartReturns()
    {
        var lookup = new Lookup();
        Registrar? kept = null;
        lookup.Start(r => kept = r);

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => kept!.Shared<IDep>(_ => new Dep("late")));

        Assert.StartsWith("IDep: registered after ServiceLookup.Start returned", failure.Message, StringComparison.Ordinal);
        Assert.Throws<ServiceRegistrationException>(() => lookup.Get<IDep>());
    }

    [Fact]
    public void Start_RunsOnce()
    {
        var lookup = new Lookup();
        lookup.Start(r => r.Shared<IDep>(_ => new Dep("first")));

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => lookup.Start(r => r.Shared<IDep>(_ => new Dep("second"))));

        Assert.Contains("already called", failure.Message, StringComparison.Ordinal);
        Assert.Equal("first", lookup.Get<IDep>().Name);
    }

    [Fact]
    public void Get_BeforeStart_SaysToCallStart()
    {
        var lookup = new Lookup();

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => lookup.Get<IDep>());

        Assert.StartsWith("ServiceLookup.Start has not completed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Get_OfAServiceNobodyRegistered_NamesIt()
    {
        var lookup = new Lookup();
        lookup.Start(_ => { });

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Get<ITop>());

        Assert.Equal(["ITop: not registered"], failure.Problems);
    }

    [Fact]
    public void AResolverKeptPastItsFactory_CannotBeUsedLater()
    {
        Resolver? kept = null;
        var lookup = new Lookup();
        lookup.Start(r =>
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
        var lookup = new Lookup();

        Assert.Throws<ArgumentNullException>(() => lookup.Start(null!));
        Assert.Throws<ArgumentNullException>(() => new Lookup().Start(r => r.Shared<IDep>(null!)));
        Assert.Throws<ArgumentNullException>(() => new Lookup().Start(r => r.Each<IDep>(null!)));
    }
}
