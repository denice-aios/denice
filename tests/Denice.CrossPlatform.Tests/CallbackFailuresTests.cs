// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The shared native callback failure recorder (core-layering design §4), on every OS.</summary>
public sealed class CallbackFailuresTests
{
    private static readonly CallbackSite Render = CallbackSite.Create("Render", typeof(TimeoutException), typeof(ObjectDisposedException));
    private static readonly CallbackSite DataOnly = CallbackSite.Create("DataOnly");

    // The two fatal types a test may construct; OutOfMemoryException and AccessViolationException are reserved by the
    // runtime (CA2201) and are refused by the same pattern.
    public static TheoryData<Exception> FatalFailures => new()
    {
        new InvalidProgramException(),
        new InsufficientExecutionStackException(),
    };

    [Fact]
    public void ANewRecorderHasNoFailureAndDoesNotThrow()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.Null(failures.First);
        failures.ThrowIfFailed();
    }

    [Fact]
    public void TheFirstFailureWinsAndLaterOnesAreIgnored()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();
        var first = new TimeoutException("first");

        Assert.True(failures.Record(Render, first));
        Assert.True(failures.Record(DataOnly, new TimeoutException("second")));

        CallbackFailure recorded = Assert.IsType<CallbackFailure>(failures.First);
        Assert.Same(Render, recorded.Site);
        Assert.Same(first, recorded.Exception);
        Assert.Equal("System.TimeoutException", recorded.Type);
    }

    [Fact]
    public void ATypeTheSiteDocumentsIsExpectedAndKeepsItsOwnMessage()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.True(failures.Record(Render, new ObjectDisposedException("stream", "The stream was disposed.")));

        CallbackFailure recorded = Assert.IsType<CallbackFailure>(failures.First);
        Assert.True(recorded.Expected);
        Assert.StartsWith("The stream was disposed.", recorded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeTheSiteDoesNotDocumentIsRecordedAsUnexpectedWithItsSiteAndType()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.True(failures.Record(DataOnly, new FormatException("bad data")));

        CallbackFailure recorded = Assert.IsType<CallbackFailure>(failures.First);
        Assert.False(recorded.Expected);
        Assert.Equal("Unexpected System.FormatException at the DataOnly callback: bad data", recorded.Message);
    }

    [Theory]
    [MemberData(nameof(FatalFailures))]
    public void AFatalFailureIsRefusedSoItStillFailsFast(Exception fatal)
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.False(failures.Record(Render, fatal));

        Assert.Null(failures.First);
    }

    [Fact]
    public void AMissingSiteOrFailureIsRefusedWithoutThrowing()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.False(failures.Record(null!, new TimeoutException()));
        Assert.False(failures.Record(Render, null!));

        Assert.Null(failures.First);
    }

    [Fact]
    public void ThrowIfFailedRethrowsTheFirstFailureWithItsSiteAndCause()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();
        var cause = new TimeoutException("the device stalled");
        _ = failures.Record(Render, cause);

        CallbackFailedException thrown = Assert.Throws<CallbackFailedException>(failures.ThrowIfFailed);

        Assert.Same(cause, thrown.InnerException);
        Assert.Same(Render, thrown.Site);
        Assert.Equal("The native Render callback failed: the device stalled", thrown.Message);
        Assert.NotNull(failures.First);
    }

    [Fact]
    public void ResetForgetsTheFailureForTheNextRun()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();
        _ = failures.Record(Render, new TimeoutException("old run"));

        failures.Reset();

        Assert.Null(failures.First);
        failures.ThrowIfFailed();
        var next = new TimeoutException("new run");
        Assert.True(failures.Record(Render, next));
        Assert.Same(next, failures.First?.Exception);
    }

    [Fact]
    public async Task ConcurrentCallbacksRecordExactlyOneOfTheirFailures()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();
        Exception[] thrown = [.. Enumerable.Range(0, 256).Select(index => new TimeoutException(index.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        bool[] recorded = new bool[thrown.Length];
        const int Workers = 8;
        using var start = new Barrier(Workers);

        // Each worker waits at the barrier for all eight, so each has its own thread: on pool threads the waiting workers
        // would hold the pool until it grew to eight, starving every other test's timers and servers meanwhile.
        await Task.WhenAll(Enumerable.Range(0, Workers).Select(worker => DedicatedThread.Run(() =>
        {
            start.SignalAndWait();
            for (int index = worker; index < thrown.Length; index += Workers)
            {
                recorded[index] = failures.Record(Render, thrown[index]);
            }
        })));

        Assert.All(recorded, Assert.True);
        CallbackFailure first = Assert.IsType<CallbackFailure>(failures.First);
        Assert.Contains(first.Exception, thrown);
        Assert.Same(first, failures.First);
    }

    [Fact]
    public void AFilteredCatchRecordsTheFailureAndLetsAFatalOneThrough()
    {
        using TestLayer layer = Begin();
        var failures = new CallbackFailures();

        Assert.Equal(-1, Callback(failures, () => throw new ObjectDisposedException("unit")));
        Assert.True(failures.First?.Expected);

        failures.Reset();
        Assert.Throws<InsufficientExecutionStackException>(() => Callback(failures, () => throw new InsufficientExecutionStackException()));
        Assert.Null(failures.First);
    }

    [Fact]
    public void ASiteIsNamedAndRequiresANameAndTypes()
    {
        Assert.Equal("Render", Render.ToString());
        Assert.Equal("Render", Render.Name);
        Assert.Throws<ArgumentException>(() => CallbackSite.Create(string.Empty));
        Assert.Throws<ArgumentNullException>(() => CallbackSite.Create("Render", null!));
    }

    [Fact]
    public void TheExceptionHasTheStandardConstructors()
    {
        Assert.Null(new CallbackFailedException().Site);
        Assert.Equal("failed", new CallbackFailedException("failed").Message);
        var cause = new TimeoutException();
        Assert.Same(cause, new CallbackFailedException("failed", cause).InnerException);
    }

    [Fact]
    public void TheDocumentedCallbackExceptionsHaveTheStandardConstructorsAndAreExpectedAtTheirSites()
    {
        var cause = new TimeoutException();
        Exception[] frames = [new BrowserFrameException(), new BrowserFrameException("frame"), new BrowserFrameException("frame", cause)];
        Exception[] devices = [new AudioDeviceException(), new AudioDeviceException("device"), new AudioDeviceException("device", cause)];
        Exception[] redirections = [new RedirectionException(), new RedirectionException("stream"), new RedirectionException("stream", cause)];

        Assert.All(frames, frame => Assert.True(CallbackSites.BrowserFrame.Expects(frame)));
        Assert.All(devices, device => Assert.True(CallbackSites.MixerRender.Expects(device)));
        Assert.All(redirections, redirection => Assert.True(CallbackSites.Redirection.Expects(redirection) && CallbackSites.SpeechHook.Expects(redirection)));
        Assert.Same(cause, frames[2].InnerException);
        Assert.Same(cause, devices[2].InnerException);
        Assert.Same(cause, redirections[2].InnerException);
        Assert.False(X11CallbackSites.X11Error.Expects(new ObjectDisposedException("display")));
        Assert.True(Win32CallbackSites.WindowProcedure.Expects(new ObjectDisposedException("window")));
    }

    // The test's layer: the product's recorder, which each owner's failures record through.
    private static TestLayer Begin() => TestLookup.Begin(Unfaked.Fail).RecordsCallbackFailures();

    // A native callback's shape: the failure is recorded and a native failure value returned, never unwound.
    private static int Callback(CallbackFailures failures, Action body)
    {
        try
        {
            body();
            return 0;
        }
        catch (Exception error) when (failures.Record(Render, error))
        {
            return -1;
        }
    }
}
