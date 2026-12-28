// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one redirection failure recorder Linux's and Windows's browser-audio redirections share, on every OS: each failure
/// goes to the registered mixer (<see cref="IMixer.RecordFailure"/>) at the redirection's callback site, a found problem
/// (Windows's refusals) is recorded as a <see cref="RedirectionException"/>, and an owner's failure is recorded as one,
/// wrapping any other exception. A fatal runtime failure is never recorded.
/// </summary>
public sealed class RedirectionFailuresTests
{
    [Fact]
    public void Record_RecordsTheFailureOnTheRegisteredMixerAtTheRedirectionSite()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);
        var failure = new RedirectionException("the stream closed");

        Assert.True(Failures().Record(failure));

        CallbackFailure recorded = Assert.IsType<CallbackFailure>(core.Failures.First);
        Assert.Same(CallbackSites.Redirection, recorded.Site);
        Assert.Same(failure, recorded.Exception);
        Assert.Equal("the stream closed", core.Failure);
    }

    [Fact]
    public void Report_RecordsAFoundProblemAsARedirectionException_WithoutThrowing()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);

        Failures().Report("the format is not carried");

        CallbackFailure recorded = Assert.IsType<CallbackFailure>(core.Failures.First);
        Assert.Same(CallbackSites.Redirection, recorded.Site);
        Assert.Equal("the format is not carried", Assert.IsType<RedirectionException>(recorded.Exception).Message);
    }

    [Fact]
    public void RecordOwner_WrapsAnotherExceptionInARedirectionException_AndKeepsTheCause()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);
        var cause = new InvalidOperationException("the owner failed");

        Assert.True(Failures().RecordOwner(cause));

        var recorded = Assert.IsType<RedirectionException>(core.Failures.First!.Exception);
        Assert.Equal("the owner failed", recorded.Message);
        Assert.Same(cause, recorded.InnerException);
    }

    [Fact]
    public void RecordOwner_RecordsARedirectionExceptionAsItIs_AndNothingForNoFailure()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);
        var failure = new RedirectionException("the owner refused");

        Assert.False(Failures().RecordOwner(null!));
        Assert.Null(core.Failures.First);
        Assert.True(Failures().RecordOwner(failure));
        Assert.Same(failure, core.Failures.First!.Exception);
    }

    [Fact]
    public void AFatalRuntimeFailure_IsNotRecorded()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);

        Assert.False(Failures().Record(new InsufficientExecutionStackException()));
        Assert.False(core.RecordFailure(CallbackSites.Redirection, new InvalidProgramException()));
        Assert.Null(core.Failures.First);
    }

    [Fact]
    public void TheMixersRecordFailure_RecordsAtTheGivenSite_AndTheFirstFailureWins()
    {
        var core = new MixerCore();
        using TestLayer layer = Begin(core);
        var first = new RedirectionException("first");

        Assert.True(core.RecordFailure(CallbackSites.Redirection, first));
        Assert.True(core.RecordFailure(CallbackSites.MixerRender, new InvalidOperationException("second")));

        Assert.Same(CallbackSites.Redirection, core.Failures.First!.Site);
        Assert.Same(first, core.Failures.First.Exception);
    }

    // The recorder as the redirections get it: from the lookup, the production class, recording through the lookup's mixer.
    private static IRedirectionFailures Failures() => ServiceLookup.Get<IRedirectionFailures>();

    private static TestLayer Begin(MixerCore core) =>
        TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures().Use<IMixer>(core).Shared<IRedirectionFailures>(_ => new RedirectionFailures());
}
