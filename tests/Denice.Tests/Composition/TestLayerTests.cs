// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The test layers a test puts on top of production (Tim: fall-through "explicit", fake on top of the real service
/// "use-wrap"), and the fast Get: what a test fakes is answered first; what it does not fake falls through to production or
/// fails by name, as the test chose; a layer flows with the test's work and nowhere else; ending it puts the layer below
/// back and disposes what it built; and a shared service already answered comes back with nothing allocated, yet a new
/// registration is seen on the next Get. Each test drives its own lookup instance.
/// </summary>
public sealed class TestLayerTests
{
    private readonly ILocator lookup = ServiceLookup.NewForTests();

    private interface IMeasured
    {
    }

    private interface IAnsweredElsewhere
    {
    }

    [Fact]
    public void AFake_IsAnsweredFirst_AndWhatTheTestDidNotFake_FallsThroughToProduction()
    {
        StartProduction();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IDep>(_ => new Dep("fake"));

        Assert.Equal("fake", lookup.Resolve<ITop>().Consumer.Dep.Name);
        Assert.Equal("fake", lookup.Resolve<IDep>().Name);

        lookup.End(test);

        Assert.Equal("real", lookup.Resolve<ITop>().Consumer.Dep.Name);
    }

    [Fact]
    public void ATestThatFailsWhatItDidNotFake_NamesTheService()
    {
        StartProduction();
        Layer test = lookup.Begin(fallsThrough: false);
        test.Shared<ITop>(l => new Top(l.Get<IConsumer>()));

        ServiceRegistrationException failure = Assert.Throws<ServiceRegistrationException>(() => lookup.Resolve<ITop>());

        Assert.Equal(["IConsumer: not faked, and this test fails what it does not fake (needed by ITop)"], failure.Problems);
        lookup.End(test);
    }

    [Fact]
    public void ATestThatFailsWhatItDidNotFake_NeedsNoProduction()
    {
        Layer test = lookup.Begin(fallsThrough: false);
        test.Use<IDep>(new Dep("alone"));

        Assert.Equal("alone", lookup.Resolve<IDep>().Name);
        Assert.Throws<ServiceRegistrationException>(() => lookup.Resolve<ITop>());
        lookup.End(test);
    }

    [Fact]
    public void ATestThatFallsThrough_NeedsProductionStarted()
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => lookup.Begin(fallsThrough: true));

        Assert.StartsWith("Production has not started for tests", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProcessTheAppStarted_CannotRunTests_AndProductionForTestsStartsOnce()
    {
        var app = ServiceLookup.NewForTests();
        app.Start(r => r.Shared<IDep>(_ => new Dep("app")));

        Assert.Throws<InvalidOperationException>(() => app.Begin(fallsThrough: false));
        Assert.Throws<InvalidOperationException>(() => app.StartForTests(_ => { }));

        StartProduction();
        lookup.StartForTests(r => r.Shared<IDep>(_ => new Dep("second")));

        Assert.Equal("real", lookup.Resolve<IDep>().Name);
        Assert.Throws<InvalidOperationException>(() => lookup.Start(_ => { }));
        Assert.Throws<ArgumentNullException>(() => lookup.StartForTests(null!));
    }

    [Fact]
    public void ATestInsideATest_EndsBackToTheOuterTest()
    {
        StartProduction();
        Layer outer = lookup.Begin(fallsThrough: true);
        outer.Use<IDep>(new Dep("outer"));
        Layer inner = lookup.Begin(fallsThrough: true);
        inner.Use<IDep>(new Dep("inner"));

        Assert.Equal("inner", lookup.Resolve<IDep>().Name);
        lookup.End(inner);
        Assert.Equal("outer", lookup.Resolve<IDep>().Name);
        lookup.End(outer);
        Assert.Equal("real", lookup.Resolve<IDep>().Name);
    }

    [Fact]
    public void Wrap_BuildsTheFakeOnTopOfTheServiceBelow()
    {
        StartProduction();
        Layer test = lookup.Begin(fallsThrough: false);
        test.Wrap<IDep>(real => new Dep("wrapped " + real.Name));

        Assert.Equal("wrapped real", lookup.Resolve<IDep>().Name);
        Assert.Equal("real", test.FromBelow<IDep>().Name);
        lookup.End(test);
    }

    [Fact]
    public async Task ALayerForTheWholeProcess_ReachesAThreadWithNoFlowOfWork_OneAtATime_AndAFlowsOwnLayerWins()
    {
        StartProduction();
        Layer process = lookup.BeginForProcess(fallsThrough: true);
        process.Use<IDep>(new Dep("process"));
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: true));

        string? seen = null;
        var thread = new Thread(() => seen = lookup.Resolve<IDep>().Name);
        thread.UnsafeStart();
        thread.Join();
        Assert.Equal("process", seen);

        Layer own = lookup.Begin(fallsThrough: true);
        own.Use<IDep>(new Dep("own"));
        Assert.Equal("own", lookup.Resolve<IDep>().Name);
        lookup.End(own);
        Assert.Equal("process", await Task.Run(() => lookup.Resolve<IDep>().Name));

        lookup.End(process);
        Assert.Equal("real", lookup.Resolve<IDep>().Name);
        Layer again = lookup.BeginForProcess(fallsThrough: false);
        lookup.End(again);
    }

    [Fact]
    public void ALayerForTheWholeProcess_CannotBeginInAProcessTheAppStarted_OrFallThroughBeforeProduction()
    {
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: true));
        _ = lookup.Start(r => r.Shared<IDep>(_ => new Dep("app")));
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: false));
    }

    [Fact]
    public void Production_AnswersTheRealService_WhateverTestLayerIsCurrent()
    {
        Assert.Throws<InvalidOperationException>(() => lookup.Production<IDep>());
        StartProduction();
        Layer test = lookup.Begin(fallsThrough: false);
        test.Use<IDep>(new Dep("fake"));

        Assert.Equal("fake", lookup.Resolve<IDep>().Name);
        Assert.Equal("real", lookup.Production<IDep>().Name);
        lookup.End(test);
    }

    [Fact]
    public void Wrap_WithNothingBelow_NamesTheService()
    {
        var bottom = new Layer();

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
        StartProduction();
        using var built = new DisposableDep();
        using var handedIn = new DisposableDep();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Shared<IDep>(_ => built);
        test.Use<IDisposable>(handedIn);
        _ = lookup.Resolve<IDep>();
        _ = lookup.Resolve<IDisposable>();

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
        StartProduction();
        Layer first = lookup.Begin(fallsThrough: true);
        Layer second = lookup.Begin(fallsThrough: true);
        second.Use<IDep>(new Dep("second"));

        lookup.End(first);

        Assert.Equal("second", lookup.Resolve<IDep>().Name);
        lookup.End(second);
    }

    [Fact]
    public async Task ALayer_FlowsIntoTheTestsOwnWork_AndTwoTestsAtOnceEachSeeTheirOwn()
    {
        StartProduction();

        string[] seen = await Task.WhenAll(
            Task.Run(() => InOwnLayer("one")),
            Task.Run(() => InOwnLayer("two")));

        Assert.Equal("one", seen[0]);
        Assert.Equal("two", seen[1]);
        Assert.Equal("real", lookup.Resolve<IDep>().Name);
    }

    [Fact]
    public void FastGet_OfASharedService_IsTheSameObject_AndAllocatesNothing()
    {
        // A type no other test asks for, so nothing running in parallel replaces the answer this test measures.
        lookup.StartForTests(r => r.Shared<IMeasured>(_ => new Measured()));
        IMeasured first = lookup.Resolve<IMeasured>();
        int different = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1000; index++)
        {
            different += ReferenceEquals(first, lookup.Resolve<IMeasured>()) ? 0 : 1;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, different);
        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void FastGet_StaysAllocationFree_WhileAnotherTestOnItsOwnLayerAnswersTheSameTypeAndRegisters()
    {
        // Another test, on another thread with its own layer, asks for the same type and registers between this test's
        // Gets: neither its answer nor its registration may drop the answer this thread keeps for its own layer.
        StartProduction();
        Layer mine = lookup.Begin(fallsThrough: true);
        IDep first = lookup.Resolve<IDep>();
        var elsewhere = ServiceLookup.NewForTests();
        int different = 0;
        int answeredElsewhere = 0;
        long allocated = 0;
        for (int index = 0; index < 100; index++)
        {
            // A thread of its own, joined, so this test's Gets all stay on this thread.
            var other = new Thread(() =>
            {
                Layer theirs = elsewhere.Begin(fallsThrough: false);
                theirs.Use<IDep>(new Dep("theirs"));
                answeredElsewhere += string.Equals(elsewhere.Resolve<IDep>().Name, "theirs", StringComparison.Ordinal) ? 1 : 0;
                elsewhere.End(theirs);
            });
            other.Start();
            other.Join();

            long before = GC.GetAllocatedBytesForCurrentThread();
            different += ReferenceEquals(first, lookup.Resolve<IDep>()) ? 0 : 1;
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
        lookup.StartForTests(r => r.Shared<IAnsweredElsewhere>(_ => new AnsweredElsewhere()));

        // This thread has no answer of its own. Reading its slot also sets up the runtime's per-thread storage for it, a
        // one-time cost of the thread, not of the Get measured below.
        Assert.Null(Answered<IAnsweredElsewhere>.Mine);
        IAnsweredElsewhere? answered = null;
        var starter = new Thread(() => answered = lookup.Resolve<IAnsweredElsewhere>());
        starter.Start();
        starter.Join();

        long before = GC.GetAllocatedBytesForCurrentThread();
        IAnsweredElsewhere here = lookup.Resolve<IAnsweredElsewhere>();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(answered, here);
        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void FastGet_OfAnEachService_IsNewEveryTime()
    {
        lookup.StartForTests(r => r.Each<IDep>(_ => new Dep("each")));

        Assert.NotSame(lookup.Resolve<IDep>(), lookup.Resolve<IDep>());
    }

    [Fact]
    public void FastGet_SeesARegistrationMadeAfterItAnswered()
    {
        StartProduction();
        Layer test = lookup.Begin(fallsThrough: true);
        Assert.Equal("real", lookup.Resolve<IDep>().Name);

        test.Use<IDep>(new Dep("late fake"));

        Assert.Equal("late fake", lookup.Resolve<IDep>().Name);
        lookup.End(test);
    }

    [Fact]
    public void AConstructorThatGetsWhileItsFactoryRuns_IsRebuiltForATestThatFakesWhatItGot()
    {
        lookup.StartForTests(r =>
        {
            r.Shared<IDep>(_ => new Dep("real"));
            r.Shared<IConsumer>(_ => new Consumer(lookup.Resolve<IDep>()));
        });
        IConsumer real = lookup.Resolve<IConsumer>();
        Layer test = lookup.Begin(fallsThrough: true);
        test.Use<IDep>(new Dep("fake"));

        IConsumer rebuilt = lookup.Resolve<IConsumer>();

        Assert.Equal("fake", rebuilt.Dep.Name);
        Assert.NotSame(real, rebuilt);
        lookup.End(test);
        Assert.Same(real, lookup.Resolve<IConsumer>());
    }

    private string InOwnLayer(string name)
    {
        Layer layer = lookup.Begin(fallsThrough: true);
        layer.Use<IDep>(new Dep(name));
        string seen = Task.Run(() => lookup.Resolve<IDep>().Name).GetAwaiter().GetResult();
        lookup.End(layer);
        return seen;
    }

    private void StartProduction() => lookup.StartForTests(r =>
    {
        r.Shared<ITop>(l => new Top(l.Get<IConsumer>()));
        r.Shared<IConsumer>(l => new Consumer(l.Get<IDep>()));
        r.Shared<IDep>(_ => new Dep("real"));
    });

    private sealed class Measured : IMeasured
    {
    }

    private sealed class AnsweredElsewhere : IAnsweredElsewhere
    {
    }
}
