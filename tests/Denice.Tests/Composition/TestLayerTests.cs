// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The test layers a test puts on the one real locator (Tim: fall-through "explicit", fake on top of the real service
/// "use-wrap"), and the fast Get: what a test fakes is answered first; what it does not fake falls through to the layer
/// below or fails by name, as the test chose; a layer flows with the test's work and nowhere else; ending it disposes what
/// it built, newest first, while it is still current (so a Dispose gets the layer's own services), then puts the layer
/// below back; and a shared service already answered comes back with nothing allocated, yet a new registration is seen on
/// the next Get. As Landorphan's locator tests do with child containers, every test works on
/// <see cref="ServiceLookup.Process"/> and gets through <see cref="ServiceLookup.Get{T}"/>: a test layer that registers the
/// small parts stands in for production, and every layer a test begins is ended.
/// </summary>
public sealed class TestLayerTests
{
    private readonly ITestLayers lookup = Locator();

    private interface IMeasured
    {
    }

    private interface IAnsweredElsewhere
    {
    }

    private interface ILate
    {
    }

    private interface ISecond
    {
    }

    private interface IDisposesOnEnd
    {
    }

    [Fact]
    public void AFake_IsAnsweredFirst_AndWhatTheTestDidNotFake_FallsThroughToTheLayerBelow()
    {
        using TestLayer production = StandInProduction();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", ServiceLookup.Get<ITop>().Consumer.Dep.Name);
        Assert.Equal("fake", ServiceLookup.Get<IDep>().Name);

        lookup.End(test);

        Assert.Equal("real", ServiceLookup.Get<ITop>().Consumer.Dep.Name);
    }

    [Fact]
    public void ATestThatFailsWhatItDidNotFake_NamesTheService()
    {
        Layer test = lookup.Begin(fallsThrough: false);
        test.Shared<ITop>(l => new Top(l.Get<IConsumer>()));

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => ServiceLookup.Get<ITop>());

        Assert.Equal(["IConsumer: not faked, and this test fails what it does not fake (needed by ITop)"], failure.Problems);
        lookup.End(test);
    }

    [Fact]
    public void ATestThatFailsWhatItDidNotFake_AnswersOnlyWhatItFaked()
    {
        Layer test = lookup.Begin(fallsThrough: false);
        test.Use<IDep>(new Dep("alone"));

        Assert.Equal("alone", ServiceLookup.Get<IDep>().Name);
        Assert.Throws<ServiceRegistrationException>(() => ServiceLookup.Get<ITop>());
        lookup.End(test);
    }

    [Fact]
    public void ProductionForTests_StartsOnce()
    {
        lookup.StartForTests(r => r.Shared<IDep>(_ => new Dep("second")));

        Assert.Throws<ServiceRegistrationException>(() => lookup.Production<IDep>());
    }

    [Fact]
    public void ATestInsideATest_EndsBackToTheOuterTest()
    {
        using TestLayer production = StandInProduction();
        Layer outer = lookup.Begin(fallsThrough: true);
        outer.Use<IDep>(new Dep("outer"));
        Layer inner = lookup.Begin(fallsThrough: true);
        inner.Use<IDep>(new Dep("inner"));

        Assert.Equal("inner", ServiceLookup.Get<IDep>().Name);
        lookup.End(inner);
        Assert.Equal("outer", ServiceLookup.Get<IDep>().Name);
        lookup.End(outer);
        Assert.Equal("real", ServiceLookup.Get<IDep>().Name);
    }

    [Fact]
    public void Wrap_BuildsTheFakeOnTopOfTheServiceBelow()
    {
        using TestLayer production = StandInProduction();
        Layer test = lookup.Begin(fallsThrough: false);
        test.Wrap<IDep>(real => new Dep("wrapped " + real.Name));

        Assert.Equal("wrapped real", ServiceLookup.Get<IDep>().Name);
        Assert.Equal("real", test.FromBelow<IDep>().Name);
        lookup.End(test);
    }

    [Fact]
    public void Production_AnswersTheRealService_WhateverTestLayerIsCurrent()
    {
        Layer test = lookup.Begin(fallsThrough: false);
        Denice.Engine.Registration.Register(test);

        IRunControl faked = ServiceLookup.Get<IRunControl>();

        Assert.NotSame(lookup.Production<IRunControl>(), faked);
        Assert.Same(lookup.Production<IRunControl>(), lookup.Production<IRunControl>());
        lookup.End(test);
        Assert.NotSame(faked, lookup.Production<IRunControl>());
    }

    [Fact]
    public void Wrap_WithNothingBelow_NamesTheService()
    {
        Layer bottom = Layer.TestHookCreateIsolatedLayer();

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => bottom.Wrap<IDep>(real => real));

        Assert.StartsWith("IDep: cannot be wrapped", failure.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => bottom.Wrap<IDep>(null!));
        Assert.Throws<ArgumentNullException>(() => bottom.Use<IDep>(null!));
        InvalidOperationException fromBelow = Assert.Throws<InvalidOperationException>(() => bottom.FromBelow<IDep>());
        Assert.StartsWith("IDep: cannot be read from below", fromBelow.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EndingALayer_DisposesWhatItBuilt_ButNotWhatTheTestHandedIn_AndTakesNoMoreRegistrations()
    {
        using var built = new DisposableDep();
        using var handedIn = new DisposableDep();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IDep>(_ => built);
        test.Use<IDisposable>(handedIn);
        _ = ServiceLookup.Get<IDep>();
        _ = ServiceLookup.Get<IDisposable>();

        lookup.End(test);
        lookup.End(test);

        Assert.Equal(1, built.Disposals);
        Assert.Equal(0, handedIn.Disposals);
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => test.Shared<ITop>(_ => null!));
        Assert.StartsWith("ITop: registered in a test layer that has ended", failure.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => lookup.End(null!));
    }

    [Fact]
    public void EndingALayerThatIsNotCurrent_LeavesTheCurrentOneInPlace()
    {
        Layer first = lookup.Begin(fallsThrough: true);
        Layer second = lookup.Begin(fallsThrough: true);
        second.Use<IDep>(new Dep("second"));

        lookup.End(first);

        Assert.Equal("second", ServiceLookup.Get<IDep>().Name);
        lookup.End(second);
    }

    [Fact]
    public async Task ALayer_FlowsIntoTheTestsOwnWork_AndTwoTestsAtOnceEachSeeTheirOwn()
    {
        using TestLayer production = StandInProduction();

        string[] seen = await Task.WhenAll(
            Task.Run(() => InOwnLayer("one")),
            Task.Run(() => InOwnLayer("two")));

        Assert.Equal("one", seen[0]);
        Assert.Equal("two", seen[1]);
        Assert.Equal("real", ServiceLookup.Get<IDep>().Name);
    }

    [Fact]
    public void FastGet_OfASharedService_IsTheSameObject_AndAllocatesNothing()
    {
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IMeasured>(_ => new Measured());
        IMeasured first = ServiceLookup.Get<IMeasured>();
        int different = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1000; index++)
        {
            different += ReferenceEquals(first, ServiceLookup.Get<IMeasured>()) ? 0 : 1;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, different);
        Assert.Equal(0L, allocated);
        lookup.End(test);
    }

    [Fact]
    public void FastGet_StaysAllocationFree_WhileAnotherTestOnItsOwnLayerAnswersTheSameTypeAndRegisters()
    {
        // Another test, on another thread with its own layer, asks for the same type and registers between this test's
        // Gets: neither its answer nor its registration may drop the answer this thread keeps for its own layer.
        using TestLayer production = StandInProduction();
        Layer mine = lookup.Begin(fallsThrough: true);
        IDep first = ServiceLookup.Get<IDep>();
        int different = 0;
        int answeredElsewhere = 0;
        long allocated = 0;
        for (int index = 0; index < 100; index++)
        {
            // A thread of its own that carries none of this test's work, joined, so this test's Gets all stay here.
            var other = new Thread(() =>
            {
                Layer theirs = lookup.Begin(fallsThrough: false);
                theirs.Use<IDep>(new Dep("theirs"));
                answeredElsewhere += string.Equals(ServiceLookup.Get<IDep>().Name, "theirs", StringComparison.Ordinal) ? 1 : 0;
                lookup.End(theirs);
            });
            other.UnsafeStart();
            other.Join();

            long before = GC.GetAllocatedBytesForCurrentThread();
            different += ReferenceEquals(first, ServiceLookup.Get<IDep>()) ? 0 : 1;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(100, answeredElsewhere);
        Assert.Equal(0, different);
        Assert.Equal(0L, allocated);
        lookup.End(mine);
    }

    [Fact]
    public void FastGet_OnAThreadThatNeverAsked_TakesTheAnswerAnotherThreadWasHanded_WithNothingAllocated()
    {
        // Core Audio's real-time thread first asks for what the starting thread already answered: it must not take the
        // full path (and the lookup's lock) for it. A type no other test asks for, so nothing in parallel replaces it.
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IAnsweredElsewhere>(_ => new AnsweredElsewhere());

        // This thread has no answer of its own. Reading its slot also sets up the runtime's per-thread storage for it, a
        // one-time cost of the thread, not of the Get measured below.
        Assert.Null(Answered<IAnsweredElsewhere>.Mine);
        IAnsweredElsewhere? answered = null;
        var starter = new Thread(() => answered = ServiceLookup.Get<IAnsweredElsewhere>());
        starter.Start();
        starter.Join();

        long before = GC.GetAllocatedBytesForCurrentThread();
        IAnsweredElsewhere here = ServiceLookup.Get<IAnsweredElsewhere>();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(answered, here);
        Assert.Equal(0L, allocated);
        lookup.End(test);
    }

    [Fact]
    public void FastGet_OfAnEachService_IsNewEveryTime()
    {
        Layer test = lookup.Begin(fallsThrough: true);
        test.Each<IDep>(_ => new Dep("each"));

        Assert.NotSame(ServiceLookup.Get<IDep>(), ServiceLookup.Get<IDep>());
        lookup.End(test);
    }

    [Fact]
    public void FastGet_SeesARegistrationMadeAfterItAnswered()
    {
        using TestLayer production = StandInProduction();
        Layer test = lookup.Begin(fallsThrough: true);
        Assert.Equal("real", ServiceLookup.Get<IDep>().Name);

        test.Use<IDep>(new Dep("late fake"));

        Assert.Equal("late fake", ServiceLookup.Get<IDep>().Name);
        lookup.End(test);
    }

    [Fact]
    public void AConstructorThatGetsWhileItsFactoryRuns_IsRebuiltForATestThatFakesWhatItGot()
    {
        using TestLayer production = TestLookup.Begin(Unfaked.Production).Register(r =>
        {
            r.Shared<IDep>(_ => new Dep("real"));
            r.Shared<IConsumer>(_ => new Consumer(ServiceLookup.Get<IDep>()));
        });
        IConsumer real = ServiceLookup.Get<IConsumer>();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Use<IDep>(new Dep("fake"));

        IConsumer rebuilt = ServiceLookup.Get<IConsumer>();

        Assert.Equal("fake", rebuilt.Dep.Name);
        Assert.NotSame(real, rebuilt);
        lookup.End(test);
        Assert.Same(real, ServiceLookup.Get<IConsumer>());
    }

    [Fact]
    public void AServiceTheLayerDisposes_GetsTheLayersOwnServicesWhileItIsDisposed()
    {
        Layer test = lookup.Begin(fallsThrough: true);
        test.Use<IDep>(new Dep("fake"));
        string? seen = null;
        test.Shared<IDisposesOnEnd>(_ => new SeesOnDispose(() => seen = ServiceLookup.Get<IDep>().Name));
        _ = ServiceLookup.Get<IDisposesOnEnd>();

        lookup.End(test);

        Assert.Equal("fake", seen);
    }

    [Fact]
    public void EndingALayer_DisposesNewestFirst_AndRefusesAServiceFirstBuiltWhileItEnds_DisposingIt()
    {
        using TestLayer production = StandInProduction();
        Layer test = lookup.Begin(fallsThrough: true);
        var order = new List<string>();
        InvalidOperationException? refused = null;
        test.Shared<IDep>(_ => new Dep("fake"));
        test.Shared<IDisposesOnEnd>(_ => new SeesOnDispose(() => order.Add("first")));
        test.Shared<ISecond>(_ => new DisposedAs(() => order.Add("second"), () => refused = Assert.Throws<InvalidOperationException>(() => ServiceLookup.Get<ILate>())));
        test.Shared<ILate>(_ => new Late(() => order.Add("late, disposed as it is refused")));
        _ = ServiceLookup.Get<IDisposesOnEnd>();
        _ = ServiceLookup.Get<ISecond>();

        lookup.End(test);

        Assert.Equal(["second", "late, disposed as it is refused", "first"], order);
        Assert.Contains(nameof(ILate), refused!.Message, StringComparison.Ordinal);
        Assert.Equal("real", ServiceLookup.Get<IDep>().Name);
    }

    [Fact]
    public async Task AServiceBuiltFromAnotherThreadWhileTheLayerIsDisposing_IsRefusedAndDisposed_NotLeft()
    {
        Layer test = lookup.Begin(fallsThrough: true);
        using var disposing = new ManualResetEventSlim();
        using var built = new ManualResetEventSlim();
        var order = new List<string>();
        test.Shared<IDisposesOnEnd>(_ => new SeesOnDispose(() =>
        {
            disposing.Set();
            built.Wait();
        }));
        test.Shared<ILate>(_ => new Late(() => order.Add("late")));
        _ = ServiceLookup.Get<IDisposesOnEnd>();

        Task ending = Task.Run(() => lookup.End(test));
        disposing.Wait();
        Exception? refused = await Record.ExceptionAsync(() => Task.Run(() => ServiceLookup.Get<ILate>()));
        built.Set();
        await ending;

        Assert.IsType<InvalidOperationException>(refused);
        Assert.Contains(nameof(ILate), refused.Message, StringComparison.Ordinal);
        Assert.Equal(["late"], order);
    }

    [Fact]
    public void EndingALayerInsideAnother_DisposesItWhileItIsCurrent_ThenTheOuterLayerIsCurrentAgain()
    {
        using TestLayer production = StandInProduction();
        Layer outer = lookup.Begin(fallsThrough: true);
        outer.Use<IDep>(new Dep("outer"));
        Layer inner = lookup.Begin(fallsThrough: true);
        inner.Use<IDep>(new Dep("inner"));
        string? seen = null;
        inner.Shared<IDisposesOnEnd>(_ => new SeesOnDispose(() => seen = ServiceLookup.Get<IDep>().Name));
        _ = ServiceLookup.Get<IDisposesOnEnd>();

        lookup.End(inner);

        Assert.Equal("inner", seen);
        Assert.Equal("outer", ServiceLookup.Get<IDep>().Name);
        lookup.End(outer);
        Assert.Equal("real", ServiceLookup.Get<IDep>().Name);
    }

    // A test layer on production that registers the three small parts, standing in for production's own.
    private static TestLayer StandInProduction() => TestLookup.Begin(Unfaked.Production).Register(r =>
    {
        r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
        r.Shared<IConsumer>(l => new Consumer(l.Get<IDep>()));
        r.Shared<IDep>(_ => new Dep("real"));
    });

    private string InOwnLayer(string name)
    {
        Layer layer = lookup.Begin(fallsThrough: true);
        layer.Use<IDep>(new Dep(name));
        string seen = Task.Run(() => ServiceLookup.Get<IDep>().Name).GetAwaiter().GetResult();
        lookup.End(layer);
        return seen;
    }

    private sealed class Measured : IMeasured
    {
    }

    private sealed class AnsweredElsewhere : IAnsweredElsewhere
    {
    }

    private sealed class SeesOnDispose(Action onDispose) : IDisposesOnEnd, IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class DisposedAs(Action onDispose, Action buildLate) : ISecond, IDisposable
    {
        public void Dispose()
        {
            onDispose();
            buildLate();
        }
    }

    private sealed class Late(Action onDispose) : ILate, IDisposable
    {
        public void Dispose() => onDispose();
    }
}
