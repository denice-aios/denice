// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The graphics crashes a diagnostics script asks for (<see cref="IGraphicsCrashTrigger"/>) wait for the browser's thread,
/// each taken once, the two apart; none is waiting until one is asked.
/// </summary>
public sealed class GraphicsCrashRequestsTests
{
    [Fact]
    public void NothingIsWaiting_UntilACrashIsAsked()
    {
        var requests = new GraphicsCrashRequests();

        Assert.False(requests.TakeNow());
        Assert.False(requests.TakeAtQuit());
    }

    [Fact]
    public void EachCrash_IsTakenOnce_AndTheOtherStaysAsItWas()
    {
        var requests = new GraphicsCrashRequests();

        requests.Ask(GraphicsCrashMoment.AtQuit);
        requests.Ask(GraphicsCrashMoment.Now);
        requests.Ask(GraphicsCrashMoment.Now);

        Assert.True(requests.TakeNow());
        Assert.False(requests.TakeNow());
        Assert.True(requests.TakeAtQuit());
        Assert.False(requests.TakeAtQuit());
    }

    [Fact]
    public void AMomentThatIsNotACrash_IsRefused()
    {
        var requests = new GraphicsCrashRequests();

        Assert.Throws<ArgumentOutOfRangeException>(() => requests.Ask((GraphicsCrashMoment)2));
        Assert.False(requests.TakeNow());
        Assert.False(requests.TakeAtQuit());
    }

    [Fact]
    public void TheTrigger_LeavesEachRequestWaitingForTheBrowser()
    {
        var requests = new GraphicsCrashRequests();
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use(requests).Shared<IGraphicsCrashTrigger>(_ => new GraphicsCrashTrigger());

        ServiceLookup.Get<IGraphicsCrashTrigger>().Request(GraphicsCrashMoment.AtQuit);

        Assert.True(requests.TakeAtQuit());
        Assert.False(requests.TakeNow());
    }
}
