// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The layers that reach beyond one test's flow of work, on the one real locator: a test layer for the whole process,
/// which every thread with no layer of its own sees, and the test process's own layer, which every test layer sits on but
/// the real layers do not. Such a layer is seen by every test running at the same time, so these run alone
/// (<see cref="WholeProcessLayers"/>), and each ends what it began.
/// </summary>
[Collection(WholeProcessLayers.Name)]
public sealed class WholeProcessLayerTests
{
    private readonly ITestLayers lookup = Locator();

    [Fact]
    public async Task ALayerForTheWholeProcess_ReachesAThreadWithNoFlowOfWork_OneAtATime_AndAFlowsOwnLayerWins()
    {
        Layer process = lookup.BeginForProcess(fallsThrough: true);
        process.Use<IDep>(new Dep("process"));
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: true));

        string? seen = null;
        var thread = new Thread(() => seen = ServiceLookup.Get<IDep>().Name);
        thread.UnsafeStart();
        thread.Join();
        Assert.Equal("process", seen);

        Layer own = lookup.Begin(fallsThrough: true);
        own.Use<IDep>(new Dep("own"));
        Assert.Equal("own", ServiceLookup.Get<IDep>().Name);
        lookup.End(own);
        Assert.Equal("process", await Task.Run(() => ServiceLookup.Get<IDep>().Name));

        lookup.End(process);
        Assert.Throws<ServiceRegistrationException>(() => ServiceLookup.Get<IDep>());
        Layer again = lookup.BeginForProcess(fallsThrough: false);
        lookup.End(again);
    }

    [Fact]
    public void TheTestProcessesOwnLayer_SitsUnderEveryTestLayer_ButNotUnderTheRealLayers()
    {
        // The test process's own layer simulates the file system; production has the real one.
        IPlatformFileSystem simulated = ServiceLookup.Get<IPlatformFileSystem>();
        IPlatformFileSystem real = lookup.Production<IPlatformFileSystem>();
        Assert.NotSame(real, simulated);

        Layer test = lookup.Begin(fallsThrough: true);
        Assert.Same(simulated, ServiceLookup.Get<IPlatformFileSystem>());
        lookup.End(test);
        Layer onReal = lookup.BeginReal();
        Assert.Same(real, ServiceLookup.Get<IPlatformFileSystem>());
        lookup.End(onReal);
        Layer whole = lookup.BeginForProcess(fallsThrough: true);
        Assert.Same(real, ServiceLookup.Get<IPlatformFileSystem>());
        Assert.Throws<InvalidOperationException>(() => lookup.BeginForProcess(fallsThrough: true));
        lookup.End(whole);
        Assert.Same(simulated, ServiceLookup.Get<IPlatformFileSystem>());
    }
}
