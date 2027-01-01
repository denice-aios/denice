// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Diagnostics browser module's calls (Diagnostics run control, "Playback activation and ownership"), against a browser
/// view with no CEF: only the module's named operations are evaluated, with JSON arguments; a call waits for a loaded page
/// and is submitted on the browser's thread as one in-process DevTools evaluation; its answer counts only under its own
/// callback identifier, from its own execution, on the same page and revision still shown; an exception, a DevTools error,
/// a submission identifier of 0 and a page replaced or lost first all fail it; stopping or releasing an execution ends what
/// it waits for and has the page release its objects; the observer moves with the browser and closes with it. And the
/// browser's Diagnostics over them: each operation's timeout covers all of it, a stop releases its execution, every stage's
/// evidence is published, and the synchronization marker presses the page AvSync's way.
/// </summary>
public sealed class PageModuleCallsTests
{
    private static readonly Guid Execution = new("6f1c0e1a-3a37-4f43-9a55-0d5d1d6c2b11");
    private static readonly Guid Other = new("0b4a2f7e-5c55-4b7a-8f0a-2a9e3b1d7c42");
    private readonly List<string> _events = [];
    private readonly FakeChromiumRuntime.FakeBrowserView _view;
    private readonly WaitedClock _clock = new();
    private readonly RecordingConsole _console = new();
    private readonly BrowserState _state = new();
    private readonly BrowserHandle _browser = new(null);

    public PageModuleCallsTests() => _view = new FakeChromiumRuntime.FakeBrowserView(_events);

    public static TheoryData<string, string> Refused() => new()
    {
        { Reply(Other, 7), $"The page answered for execution {Other}, not {Execution}." },
        { Reply(Execution, 6), "The page answered for revision 6 while revision 7 was asked and revision 7 is shown." },
        { """{"result":{"type":"object","className":"Error"},"exceptionDetails":{"text":"Uncaught","exception":{"description":"Error: the audio context stayed suspended"}}}""", "The page failed: Error: the audio context stayed suspended" },
        { """{"result":{"type":"undefined"}}""", """The page answered no value: {"result":{"type":"undefined"}}""" },
    };

    [Fact]
    public void TheModule_OffersOnlyItsNamedOperations_AndTheExpressionCarriesTheArgumentsAsJsonData()
    {
        PageModule.Operations.Keys.Should().BeEquivalentTo(Enum.GetValues<PageOperation>());
        foreach (string name in PageModule.Operations.Values)
        {
            PageModule.Module.Should().MatchRegex($@"\n    (async )?{name}\(args\) \{{", "the module's operations table defines {0}", name);
        }

        PageModule.Module.Should().Contain("if (!Object.hasOwn(operations, operation))", "the module refuses any other operation name");
        var arguments = new JsonObject { ["name"] = "'); alert(1); ('" };

        string expression = PageModule.Expression(PageOperation.Tone, arguments);

        expression.Should().StartWith(PageModule.Module + "\n;globalThis.__deniceDiagnostics.run(\"tone\", ");
        string json = expression[(PageModule.Module.Length + "\n;globalThis.__deniceDiagnostics.run(\"tone\", ".Length)..^2];
        JsonNode.Parse(json)!["name"]!.GetValue<string>().Should().Be("'); alert(1); ('", "the script's text reaches the page only as a JSON string");
    }

    [Fact]
    public async Task ACall_WaitsForALoadedPage_ThenIsOneEvaluation_AndItsOwnAnswerCompletesIt()
    {
        using TestLayer t = Begin();
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Close, new JsonObject { ["context"] = "first" }, CancellationToken.None);

        Pump();
        _view.Evaluations.Should().BeEmpty("no page is loaded yet");
        Show(7);
        Pump();

        FakeChromiumRuntime.Evaluation submitted = _view.Evaluations.Should().ContainSingle().Subject;
        submitted.Browser.Should().BeSameAs(_browser);
        submitted.Expression.Should().EndWith($$"""run("close", {"context":"first","execution":"{{Execution}}"});""");
        FakeChromiumRuntime.DevToolsObservation observer = _view.Observations.Should().ContainSingle().Subject;
        observer.Answer(submitted.Id + 1, true, Reply(Execution, 7));
        call.IsCompleted.Should().BeFalse("an answer under another identifier is not this call's");
        observer.Answer(submitted.Id, true, Reply(Execution, 7, "\"state\":\"closed\""));

        PageAnswer answer = await call;
        answer.Value["state"]!.GetValue<string>().Should().Be("closed");
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task AnAnswer_OfAnotherExecutionOrRevision_OrWithAnException_OrNoValue_FailsTheCall(string reply, string reason)
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();

        _view.Observations[0].Answer(_view.Evaluations[0].Id, true, reply);

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(reason);
    }

    [Fact]
    public async Task ADevToolsError_FailsTheCall()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();

        _view.Observations[0].Answer(_view.Evaluations[0].Id, false, """{"code":-32000,"message":"Execution context was destroyed."}""");

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("DevTools refused the call: Execution context was destroyed.");
    }

    [Fact]
    public async Task ASubmissionDevToolsDidNotAccept_FailsTheCall()
    {
        using TestLayer t = Begin();
        Show(7);
        _view.RefuseEvaluations = true;
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);

        Pump();

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("DevTools did not accept the call (submission identifier 0).");
    }

    [Fact]
    public async Task APageReplacedBeforeItAnswered_FailsTheCall_AndItsLateAnswerDoesNotCount()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Schedule, [], CancellationToken.None);
        Pump();

        _state.OnLoadStart(isMain: true);
        Pump();
        _view.Observations[0].Answer(_view.Evaluations[0].Id, true, Reply(Execution, 7));

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The page was replaced before it answered.");
        _view.Observations.Should().ContainSingle("the same browser keeps its observer").Which.Closed.Should().BeFalse();
    }

    [Fact]
    public async Task ANewBrowser_FailsWhatTheOldOneHadNotAnswered_AndMovesTheObserverToIt()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();
        var replacement = new BrowserHandle(null);

        _state.OnAfterCreated(replacement);
        Pump();

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The page was replaced before it answered.");
        _view.Observations.Should().HaveCount(2);
        _view.Observations[0].Closed.Should().BeTrue("the observer closes with its browser");
        _view.Observations[1].Browser.Should().BeSameAs(replacement);
        _view.Observations[1].Closed.Should().BeFalse();
    }

    [Fact]
    public async Task ABrowserThatIsNotLive_FailsWhatItHadNotAnswered_AsLost()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> call = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();

        ServiceLookup.Get<PageModuleCalls>().Pump(_state, live: false);

        (await FluentActions.Awaiting(() => call).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The page was lost before it answered.");
        _view.Observations[0].Closed.Should().BeTrue();
    }

    [Fact]
    public async Task StoppingACall_AbandonsIt_BeforeOrAfterItIsSubmitted()
    {
        using TestLayer t = Begin();
        using var stop = new CancellationTokenSource();
        Task<PageAnswer> waiting = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], stop.Token);

        await stop.CancelAsync();
        Show(7);
        Pump();

        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();
        _view.Evaluations.Should().BeEmpty("an abandoned call is never submitted");
    }

    [Fact]
    public async Task ReleasingAnExecution_FailsWhatItWaitsFor_HasThePageReleaseIt_AndReleasingAgainDoesNothing()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> mine = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Finish, [], CancellationToken.None);
        Task<PageAnswer> theirs = ServiceLookup.Get<PageModuleCalls>().CallAsync(Other, PageOperation.Finish, [], CancellationToken.None);

        ServiceLookup.Get<PageModuleCalls>().Release(Execution);
        ServiceLookup.Get<PageModuleCalls>().Release(Execution);
        Pump();

        (await FluentActions.Awaiting(() => mine).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The execution was released before the page answered.");
        theirs.IsCompleted.Should().BeFalse("another execution's call is not released");
        _view.Evaluations.Select(evaluation => Operation(evaluation.Expression)).Should().Equal("finish", "release");
        _view.Evaluations[1].Expression.Should().EndWith($$"""run("release", {"execution":"{{Execution}}"});""");
    }

    [Fact]
    public async Task AReleasedExecution_IsNeverReopened_ACallAskedAfterItsReleaseIsRefusedAndNeverReachesThePage()
    {
        using TestLayer t = Begin();
        Show(7);
        ServiceLookup.Get<PageModuleCalls>().Release(Execution);
        Pump();
        int before = _view.Evaluations.Count;

        Task<PageAnswer> late = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.LeadPrepare, [], CancellationToken.None);
        Pump();

        (await FluentActions.Awaiting(() => late).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The execution was released; it never calls the page again.");
        _view.Evaluations.Should().HaveCount(before, "nothing of a released execution is evaluated in the page again");
    }

    [Fact]
    public async Task ClosingTheBrowser_FailsEveryRequest_AndClosesTheObserver()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> submitted = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();
        _state.Ready = false;
        Task<PageAnswer> waiting = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Tone, [], CancellationToken.None);
        Pump();

        ServiceLookup.Get<PageModuleCalls>().Close();

        (await FluentActions.Awaiting(() => submitted).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The page was lost before it answered.");
        (await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The browser closed before the page answered.");
        _view.Observations[0].Closed.Should().BeTrue();
    }

    [Fact]
    public async Task APress_IsDeliveredOnlyOnThePageThatGaveItsPoint()
    {
        using TestLayer t = Begin();
        Show(7);
        Task<PageAnswer> armed = ServiceLookup.Get<PageModuleCalls>().CallAsync(Execution, PageOperation.Arm, [], CancellationToken.None);
        Pump();
        _view.Observations[0].Answer(_view.Evaluations[0].Id, true, Reply(Execution, 7, "\"x\":320,\"y\":180"));
        long page = (await armed).Page;

        Task pressed = ServiceLookup.Get<PageModuleCalls>().PressAsync(Execution, page, new PagePoint(320, 180), CancellationToken.None);
        Pump();
        await pressed;
        _state.OnLoadStart(isMain: true);
        _state.OnLoadEnd(isMain: true, _state.Requested!.AbsoluteUri, 200);
        Task late = ServiceLookup.Get<PageModuleCalls>().PressAsync(Execution, page, new PagePoint(320, 180), CancellationToken.None);
        Pump();

        _events.Should().Equal("move 320,180 False", "click 320,180 0 False 1", "click 320,180 0 True 1");
        (await FluentActions.Awaiting(() => late).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The page was replaced before it was pressed.");
    }

    [Fact]
    public async Task ATone_PastItsTimeout_FailsNamingTheTone()
    {
        using TestLayer t = Begin();
        Show(7);
        Task tone = ServiceLookup.Get<IBrowserDiagnostics>().ToneAsync(Execution, ToneOf(timeout: 5), CancellationToken.None);
        Pump();

        _clock.Advance(TimeSpan.FromSeconds(5));

        (await FluentActions.Awaiting(() => tone).Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Be("The tone before did not finish within 5 seconds.");
    }

    [Fact]
    public async Task StoppingATone_StopsTheExecutionsSourcesAndClosesItsContextsInThePage()
    {
        using TestLayer t = Begin();
        using var stop = new CancellationTokenSource();
        Show(7);
        Task tone = ServiceLookup.Get<IBrowserDiagnostics>().ToneAsync(Execution, ToneOf(timeout: 5), stop.Token);
        Pump();

        await stop.CancelAsync();
        await FluentActions.Awaiting(() => tone).Should().ThrowAsync<OperationCanceledException>();
        Pump();

        _view.Evaluations.Select(evaluation => Operation(evaluation.Expression)).Should().Equal("tone", "release");
    }

    [Fact]
    public async Task ASequence_SchedulesThenWaitsForItsSources_PublishingEachStagesEvidence()
    {
        using TestLayer t = Begin();
        Show(7);
        var sequence = new AudioSequence("ramps", "ramps", true, false, [new AudioSegment("lead", AudioWaveform.Ramp, TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.4), 0.5, AudioChannel.Left, null)], TimeSpan.FromSeconds(6));
        Task played = ServiceLookup.Get<IBrowserDiagnostics>().SequenceAsync(Execution, sequence, CancellationToken.None);
        Pump();

        _view.Evaluations[0].Expression.Should().EndWith($$"""run("schedule", {"name":"ramps","context":"ramps","open":true,"keepOpen":false,"segments":[{"name":"lead","waveform":"ramp","offset":0.1,"seconds":0.4,"level":0.5,"channel":"left","frequencyHz":null}],"execution":"{{Execution}}"});""");
        _view.Observations[0].Answer(_view.Evaluations[0].Id, true, Reply(Execution, 7, "\"sampleRate\":48000,\"contextSeconds\":1.25"));
        await WhenAsync(() => _view.Evaluations.Count < 2);
        _view.Evaluations[1].Expression.Should().EndWith($$"""run("finish", {"name":"ramps","execution":"{{Execution}}"});""");
        _view.Observations[0].Answer(_view.Evaluations[1].Id, true, Reply(Execution, 7, "\"ended\":[{\"name\":\"lead\"}]"));
        await played;

        _console.Output.Split('\n').Where(line => line.StartsWith("browser audio", StringComparison.Ordinal)).Should().Equal(
            $$"""browser audio sequence name=ramps context=ramps state=scheduled evidence={"execution":"{{Execution}}","revision":7,"sampleRate":48000,"contextSeconds":1.25} ms=0""",
            $$"""browser audio sequence name=ramps context=ramps state=ended evidence={"execution":"{{Execution}}","revision":7,"ended":[{"name":"lead"}]} ms=0""");
    }

    [Fact]
    public async Task ASyncMarker_LaysTheLayer_PressesToStartItsAudio_ThenAfterASecondPressesForTheFlash_ThenWaitsASecond()
    {
        using TestLayer t = Begin();
        Show(7);
        Task marked = ServiceLookup.Get<IBrowserDiagnostics>().SyncMarkerAsync(Execution, "screen-sync", TimeSpan.FromSeconds(10), CancellationToken.None);
        Pump();
        Operation(_view.Evaluations[0].Expression).Should().Be("arm");
        _view.Observations[0].Answer(_view.Evaluations[0].Id, true, Reply(Execution, 7, "\"x\":320,\"y\":180"));

        await WhenAsync(() => _events.Count < 3);
        _events.Should().Equal("move 320,180 False", "click 320,180 0 False 1", "click 320,180 0 True 1");
        DateTimeOffset activation = _clock.GetUtcNow();

        // The marker's timers: its 10-second bound, the second after the activation press, the second after the flash press.
        PauseOnceWaiting(timers: 2);
        await WhenAsync(() => _events.Count < 6);
        DateTimeOffset flash = _clock.GetUtcNow();
        PauseOnceWaiting(timers: 3);
        await marked;

        (flash - activation).Should().BeGreaterThanOrEqualTo(BrowserDiagnostics.SyncPause, "the flash comes a second after the activation press");
        (_clock.GetUtcNow() - activation).Should().BeGreaterThanOrEqualTo(BrowserDiagnostics.SyncPause * 2, "a trailing second follows the flash");
        _events.Skip(3).Should().Equal("move 320,180 False", "click 320,180 0 False 1", "click 320,180 0 True 1");
        _console.Output.Split('\n').Where(line => line.StartsWith("sync-marker", StringComparison.Ordinal)).Select(line => line[..line.IndexOf(" ms=", StringComparison.Ordinal)]).Should().Equal(
            $$"""sync-marker name=screen-sync state=armed evidence={"execution":"{{Execution}}","revision":7,"x":320,"y":180}""",
            "sync-marker name=screen-sync state=activation-pressed",
            "sync-marker name=screen-sync state=flash-pressed");
    }

    // The module's answer by value for an execution and revision, with more fields.
    private static string Reply(Guid execution, long revision, string more = "") =>
        "{\"result\":{\"type\":\"object\",\"value\":{\"execution\":\"" + execution.ToString() + "\",\"revision\":" + revision.ToString(CultureInfo.InvariantCulture) + (more.Length > 0 ? "," + more : string.Empty) + "}}}";

    // The module operation an expression calls.
    private static string Operation(string expression)
    {
        string call = expression[(expression.LastIndexOf(".run(\"", StringComparison.Ordinal) + 6)..];
        return call[..call.IndexOf('"', StringComparison.Ordinal)];
    }

    private static ToneSpec ToneOf(double timeout) => new("before", 440, TimeSpan.FromSeconds(1), 0.25, AudioChannel.Both, TimeSpan.FromSeconds(timeout));

    // The browser's turn, on this test's thread as the browser's thread.
    private void Pump() => ServiceLookup.Get<PageModuleCalls>().Pump(_state, live: true);

    // Shows a loaded application page of a revision in the test's browser.
    private void Show(long revision)
    {
        _state.OnAfterCreated(_browser);
        _state.Request(ApplicationPageRevision.Of(new Uri("http://127.0.0.1:5000/"), revision));
        _state.OnLoadStart(isMain: true);
        _state.OnLoadEnd(isMain: true, _state.Requested!.AbsoluteUri, 200);
    }

    // Pumps the browser while the condition holds, letting the operation's own continuations run between turns.
    private Task WhenAsync(Func<bool> pending)
    {
        _ = SpinWait.SpinUntil(() => PumpedPast(pending), TimeSpan.FromSeconds(10));
        return Task.CompletedTask;
    }

    // Once the code under test waits on the fake clock with its given count of timers, moves the clock on one marker pause:
    // the clock moves only when the code is waiting on it, never on how fast this machine reaches that wait.
    private void PauseOnceWaiting(int timers)
    {
        SpinWait.SpinUntil(() => _clock.Timers >= timers, TimeSpan.FromSeconds(10)).Should().BeTrue("the marker waits on its clock with {0} timers", timers);
        _clock.Timers.Should().Be(timers, "nothing else waits on the clock meanwhile");
        _clock.Advance(BrowserDiagnostics.SyncPause);
    }

    // One browser turn, then whether the condition no longer holds.
    private bool PumpedPast(Func<bool> pending)
    {
        Pump();
        return !pending();
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use<IBrowserView>(_view)
        .Shared(_ => new PageModuleCalls())
        .Shared<IBrowserDiagnostics>(_ => new BrowserDiagnostics())
        .Shared<IRedirectionProbe>(_ => new NoRedirectionProbe())
        .Use<TimeProvider>(_clock)
        .Use(TestRunClock.Create(_clock))
        .Use(_console.Console);

    // A fake clock that counts the timers made on it (bounds and delays), each counted once it is registered.
    private sealed class WaitedClock : FakeTimeProvider
    {
        private int _timers;

        internal int Timers => Volatile.Read(ref _timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            _ = Interlocked.Increment(ref _timers);
            return timer;
        }
    }
}
