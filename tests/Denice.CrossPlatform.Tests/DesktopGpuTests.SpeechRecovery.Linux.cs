// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Settings;
using Denice.Engine;
using Denice.Engine.Messages;
using Denice.TestHelpers;
using Denice.Tests;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech recovery fixture: the real Linux desktop run (<see cref="DesktopRun"/>.Run on the registered Linux
/// platform, with its real page follower) over the real <see cref="ApplicationSupervisor"/>, whose attempts are real application servers
/// (<see cref="RealApplicationHost"/>), with the production page speech and the test-only stub engine attached through
/// IApplicationSession.Attach as the desktop attaches it. While an utterance is sounding, the supervisor's current attempt is
/// stopped underneath it (<see cref="RealApplicationHost.Attempt.StopUnderneathAsync"/>, as ApplicationRecoveryIntegrationTests
/// does): its host stops, closing its listener and the speech connection, the supervisor's watch sees the attempt stopping
/// and starts a new one on a new port, the follower navigates the browser there, the extension's content script stores the
/// new origin and the worker reconnects; then the page speaks again. DevTools only observes and evaluates the page's own
/// speak calls; it never navigates. Its page session is attached, with the Page domain enabled, before the host may start the
/// first attempt (<see cref="SpeechRecoveryRun.ObserversAttached"/>), so the follower's first navigation is always among its
/// Page.frameNavigated events. The seven verdicts (<see cref="SpeechRecoveryVerdicts"/>) are written with the bridge's
/// journal to speech-recovery.json in the fixture's output directory after a normal run, after a failure, and by the
/// watchdog before it ends a run that has not finished. When its steps end, whether they finished or a step failed, the
/// fixture asks for the desktop's normal shutdown (<see cref="IRunControl.RequestEnd"/>), the shutdown <c>application.stop</c>
/// asks for; a run whose steps never end is ended by the watchdog.
/// </summary>
public sealed partial class DesktopGpuTests
{
    private const string SpeechRecoveryScenario = "speech-recovery";

    /// <summary>The recovery scenario's local debugging port, through which the fixture observes the page.</summary>
    private const int SpeechRecoveryDebugPort = 9226;

    /// <summary>The evidence file's name.</summary>
    private const string SpeechRecoveryEvidence = "speech-recovery.json";

    /// <summary>Twenty words, 6 s of stub speech, so the utterance is still sounding when the attempt stops after its second word.</summary>
    private const string InterruptedText = "one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty";

    private const string SubsequentText = "after recovery speech";

    private static readonly TimeSpan FirstReadyLimit = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan RecoveryStepLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RecoveryConnectLimit = TimeSpan.FromSeconds(20);

    /// <summary>The whole scenario's bound, inside the child's 90 s: only a call that never returns reaches it.</summary>
    private static readonly TimeSpan SpeechRecoveryWatchdog = TimeSpan.FromSeconds(80);

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Unstable(CefXFreeAllocatorMismatch, CefXFreeIssue, CefXFreeAbort)]
    public async Task PageSpeechDuringAnUtteranceRecoversThroughTheSupervisorsNewAttemptAndTheFollowersNavigation()
    {
        // The desktop's CEF runs on the main application thread, so the scenario runs in a bounded child of this executable.
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        await FixtureChildProcess.RunToSuccessAsync(_output, SpeechRecoveryScenario, directory, [], (processId, artifacts) => CaptureThreadStatesAsync(processId, artifacts));
    }

    private static void AssertSpeechRecovery(TestLayer t, string output)
    {
        using var recovery = new SpeechRecoveryRun(output, t);
        if (PulseServerMissing() is { } missing)
        {
            _ = recovery.Write("precondition: " + missing);
            Assert.Fail(missing);
        }

        using ITimer watchdog = ServiceLookup.Get<TimeProvider>().CreateTimer(_ => recovery.Abandon(), null, SpeechRecoveryWatchdog, Timeout.InfiniteTimeSpan);
        string? failure = null;
        Task? drive = null;
        JsonObject? report;
        try
        {
            IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
            RecoverySteps steps = recovery.Steps;

            // Page readiness requires the same screen connection as a normal desktop launch.
            ScreenChannel screen = ScreenChannel.Create(ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N"), recovery.Observed.Stage);
            using IDisposable attached = recovery.Session.Attach(screen.Endpoint());
            drive = Task.Run(() => DriveSpeechRecoveryAsync(steps));
            recovery.Observed.Stage("speech recovery run");
            _ = t.Settings(s => s.Override(BrowserSettings.DebugPort, SpeechRecoveryDebugPort).Run(null));
            int exit = desktop.RunAndShutDown(run => run.Run(recovery.Session, QuietStartup.Create(ServiceLookup.Get<TimeProvider>(), recovery.ShowFinished)));
            recovery.DesktopStatistics = desktop.LastFrameStatistics;
            ServiceLookup.Get<IConsole>().WriteLine(recovery.DesktopStatistics);
            failure = exit == 0 ? desktop.LastAudioError : "the desktop run exited " + exit.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception error)
        {
            // Recorded in the evidence file, then the fixture fails with the run's own exception.
            failure ??= error.ToString();
            throw;
        }
        finally
        {
            // On every path the steps finish within their bound before the run's parts are released, and the evidence is
            // written; a later failure is reported only when nothing failed before it.
            if (drive is not null && !drive.Wait(RecoveryConnectLimit))
            {
                failure ??= string.Create(CultureInfo.InvariantCulture, $"the recovery steps did not finish within {RecoveryConnectLimit.TotalSeconds:F0} s of the desktop run");
            }

            string? released = recovery.Release();
            failure ??= released;
            _ = watchdog.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            report = recovery.Write(failure ?? recovery.Observed.Failure);
        }

        Assert.NotNull(report);
        ServiceLookup.Get<IConsole>().WriteLine("Speech recovery verdicts: " + report["verdicts"]!.ToJsonString() + " reasons: " + report["reasons"]!.ToJsonString());
        Assert.True((bool)report["accept"]!, report["verdicts"]!.ToJsonString() + " " + report["reasons"]!.ToJsonString());
    }

    /// <summary>
    /// The scenario's steps beside the desktop run, each bounded: attach to the page and enable its Page domain, then let the
    /// host start the first attempt, so no main-frame navigation of the follower precedes the observation (PR #32's GPU run
    /// 46358678387 attempt 1 attached after the follower had already navigated to the first attempt, and recorded only the
    /// startup page and the new attempt); wait for the first attempt and the extension's connection,
    /// speak the long utterance, stop the attempt once two of its words have sounded, wait for the new attempt, the worker's
    /// reconnection and the follower's navigation, then speak again. A step's failure (a bound passed, a DevTools or server
    /// connection failed, a reply was malformed) is recorded in the observation; any other exception is a fixture bug and
    /// fails the fixture when the steps are joined.
    /// </summary>
    private static async Task DriveSpeechRecoveryAsync(RecoverySteps recovery)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        SpeechRecoveryObservation run = recovery.Observed;
        try
        {
            using DevToolsSession page = await ObservePageBeforeTheFirstAttemptAsync(clock, recovery).ConfigureAwait(false);
            try
            {
                ReadyAddress first = await recovery.Ready.Reader.ReadAsync().AsTask().WaitAsync(FirstReadyLimit, clock).ConfigureAwait(false);
                run.FirstAddress = first.Address;
                run.Stage("first attempt ready at " + first.Address);
                using DevToolsSession? worker = await AttachSpeechWorkerAsync(clock, run).ConfigureAwait(false);
                try
                {
                    await SpeakUntilSoundingAsync(clock, recovery, page, first.Address).ConfigureAwait(false);

                    // The outage: the supervisor's current attempt is stopped underneath it, as a real server outage ends it.
                    run.InducedMs = HostMilliseconds(clock);
                    await recovery.Host.Servers[0].StopUnderneathAsync().WaitAsync(RecoveryStepLimit, clock).ConfigureAwait(false);
                    run.StoppedMs = HostMilliseconds(clock);
                    run.Stage("first attempt stopped underneath the supervisor");
                    await RecoverAndSpeakAsync(clock, recovery, page, first.Address).ConfigureAwait(false);
                    if (worker is not null)
                    {
                        // Reads the worker's pending Network events, the reconnection's handshake among them.
                        run.Command("Runtime.evaluate");
                        _ = await worker.SendAsync("Runtime.evaluate", new JsonObject { ["expression"] = "1" }, RecoveryStepLimit).ConfigureAwait(false);
                    }

                    run.Stage("steps finished");
                }
                finally
                {
                    if (worker is not null)
                    {
                        run.WorkerEvents = worker.Events;
                    }
                }
            }
            finally
            {
                run.PageEvents = page.Events;
            }
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or InvalidOperationException or IOException or System.Net.WebSockets.WebSocketException or HttpRequestException or JsonException)
        {
            run.Fail(error.ToString());
        }
        finally
        {
            // The steps end the run as application.stop does, after a success, a recorded failure or a fixture bug alike: the
            // desktop's normal shutdown, so a failed step closes Denice normally and its own error is what the evidence
            // reports (Tim, Dec 21: no speech actions in this delivery, so this test keeps its own steps and ends itself).
            ServiceLookup.Get<IRunControl>().RequestEnd();
        }
    }

    /// <summary>
    /// Attaches to the page and enables its Runtime and Page domains, then lets the host start the first attempt; the gate is
    /// released on every path, so a failed attach is recorded rather than holding the supervisor's first attempt.
    /// </summary>
    /// <param name="clock">The fixture's clock.</param>
    /// <param name="recovery">The recovery run's steps.</param>
    /// <returns>The page's DevTools session, owned by the caller.</returns>
    private static async Task<DevToolsSession> ObservePageBeforeTheFirstAttemptAsync(TimeProvider clock, RecoverySteps recovery)
    {
        SpeechRecoveryObservation run = recovery.Observed;
        DevToolsSession? page = null;
        try
        {
            page = await DevToolsSession.AttachAsync(SpeechRecoveryDebugPort, clock).ConfigureAwait(false);
            _ = await run.SendAsync(page, "Runtime.enable").ConfigureAwait(false);
            _ = await run.SendAsync(page, "Page.enable").ConfigureAwait(false);
            run.Stage("page observed before the first attempt may start");

            // Ownership of the session passes to the caller.
            DevToolsSession observed = page;
            page = null;
            return observed;
        }
        finally
        {
            recovery.ObserversAttached.TrySetResult();

            // A page whose domains could not be enabled keeps its events in the evidence and is released here.
            if (page is not null)
            {
                run.PageEvents = page.Events;
            }

            page?.Dispose();
        }
    }

    /// <summary>Attaches to the speech extension's service worker, or records why it could not.</summary>
    private static async Task<DevToolsSession?> AttachSpeechWorkerAsync(TimeProvider clock, SpeechRecoveryObservation run)
    {
        try
        {
            run.Command("Network.enable");
            DevToolsSession worker = await DevToolsSession.AttachServiceWorkerAsync(SpeechRecoveryDebugPort, clock, SpeechExtension.Origin, TimeSpan.FromSeconds(10), RecoveryStepLimit).ConfigureAwait(false);
            run.WorkerTarget = "attached: the service_worker target at " + SpeechExtension.Origin + "/";
            return worker;
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.Net.WebSockets.WebSocketException or HttpRequestException)
        {
            run.WorkerTarget = "not attached: " + error.Message;
            return null;
        }
    }

    /// <summary>Waits for the extension on the first attempt's page, then speaks the long utterance until two words have sounded.</summary>
    private static async Task SpeakUntilSoundingAsync(TimeProvider clock, RecoverySteps recovery, DevToolsSession page, Uri first)
    {
        // The speech starts once the boot show is over, so the show's sound is not in the mix the speech is measured in.
        await BootAudio.WhenOverAsync(recovery.IsBootShowOver, clock).ConfigureAwait(false);
        recovery.Observed.BootShowOverMs = HostMilliseconds(clock);
        recovery.Observed.Stage("boot show over");
        await DefineOnAttemptPageAsync(clock, recovery, page, first, "the first attempt").ConfigureAwait(false);
        string speaking = await recovery.Observed.EvaluateAsync(page, Speak(SpeechRecoveryVerdicts.Interrupted, InterruptedText, wait: false), RecoveryStepLimit).ConfigureAwait(false);
        recovery.Observed.Stage("interrupted utterance: " + speaking);
        await UntilAsync(clock, () => Task.FromResult(recovery.Observer.Dispatches.Count(item => string.Equals(item.Event.Type, "word", StringComparison.Ordinal)) >= 2), RecoveryStepLimit, "the interrupted utterance did not sound two words").ConfigureAwait(false);
    }

    /// <summary>Waits for the new attempt, the worker's reconnection and the follower's navigation, then speaks again.</summary>
    private static async Task RecoverAndSpeakAsync(TimeProvider clock, RecoverySteps recovery, DevToolsSession page, Uri first)
    {
        SpeechRecoveryObservation run = recovery.Observed;
        ReadyAddress second = await NextAddressAsync(recovery.Ready.Reader, first).WaitAsync(RecoveryConnectLimit, clock).ConfigureAwait(false);
        run.SecondAddress = second.Address;
        run.SecondReadyMs = second.HostMs;
        run.Stage("new attempt ready at " + second.Address);
        await DefineOnAttemptPageAsync(clock, recovery, page, second.Address, "the new attempt").ConfigureAwait(false);
        string after = await run.EvaluateAsync(page, Speak(SpeechRecoveryVerdicts.After, SubsequentText, wait: true), RecoveryStepLimit).ConfigureAwait(false);
        run.Stage("utterance after recovery: " + after);
        await Task.Delay(TimeSpan.FromMilliseconds(300), clock).ConfigureAwait(false);
        run.FinalPageUrl = JsonNode.Parse(await run.EvaluateAsync(page, "location.href", RecoveryStepLimit).ConfigureAwait(false))?.GetValue<string>();
    }

    /// <summary>
    /// Waits until the extension's worker has connected to an attempt (and declared its voice) and the page shows that
    /// attempt, which only the follower navigates to, then defines the page code there.
    /// </summary>
    private static async Task DefineOnAttemptPageAsync(TimeProvider clock, RecoverySteps recovery, DevToolsSession page, Uri attempt, string name)
    {
        SpeechRecoveryObservation run = recovery.Observed;
        string origin = attempt.GetLeftPart(UriPartial.Authority);
        await UntilAsync(clock, () => Task.FromResult(ConnectedTo(recovery.Observer, origin) && recovery.Observer.Logged("declared")), RecoveryConnectLimit, "the speech extension did not connect to " + name + " and declare its voice").ConfigureAwait(false);
        await UntilAsync(clock, async () => string.Equals(await PageOriginAsync(run, page).ConfigureAwait(false), origin, StringComparison.Ordinal), RecoveryConnectLimit, "the page did not show " + name).ConfigureAwait(false);
        run.Stage("extension connected and page shown at " + origin);
        _ = await run.EvaluateAsync(page, SpeechRecoveryScript.Define, RecoveryStepLimit).ConfigureAwait(false);
    }

    /// <summary>
    /// The fixture job's PulseAudio precondition: it starts a user PulseAudio with only a null sink and exports PULSE_SERVER,
    /// so Chromium's audio takes its Pulse path, which DENICE redirects, rather than falling back to a fake output. Checked
    /// before the desktop starts, bounded at 10 s, so a missing server fails the case at once with its reason.
    /// </summary>
    /// <returns>Why the precondition fails, or null.</returns>
    private static string? PulseServerMissing()
    {
        string? server = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("PULSE_SERVER");
        if (string.IsNullOrEmpty(server))
        {
            return "PULSE_SERVER is not set: the fixture job must start a user PulseAudio with a null sink and export PULSE_SERVER before this case runs.";
        }

        ITestProcess process;
        try
        {
            process = TestProcess.Start(new TestProcessStart("pactl", ["info"], [], RedirectInput: false, RedirectOutput: true, RedirectError: true));
        }
        catch (System.ComponentModel.Win32Exception missing)
        {
            return "pactl was not found on the test host, so the PulseAudio server at PULSE_SERVER=" + server + " could not be checked: " + missing.Message;
        }

        using (process)
        {
            Task<string> answer = FixtureChildProcess.ReadTextAsync(process.StandardOutput);
            Task<string> errors = FixtureChildProcess.ReadTextAsync(process.StandardError);
            int exitCode;
            try
            {
                exitCode = process.WaitForExitAsync(TimeSpan.FromSeconds(10), ServiceLookup.Get<TimeProvider>()).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                process.Kill(entireTree: false);
                return "pactl info did not answer within 10 s for PULSE_SERVER=" + server + ".";
            }

            if (exitCode != 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"pactl info failed (exit {exitCode}) for PULSE_SERVER={server}: {errors.GetAwaiter().GetResult().Trim()}");
            }

            FixtureChildProcess.Stage("PulseAudio at PULSE_SERVER=" + server + ": " + answer.GetAwaiter().GetResult().Split('\n').FirstOrDefault(line => line.StartsWith("Server Name", StringComparison.Ordinal)));
            return null;
        }
    }

    private static string Speak(string tag, string text, bool wait) =>
        $"deniceRecovery({new JsonObject { ["tag"] = tag, ["text"] = text, ["voice"] = StubSpeechEngine.VoiceName, ["wait"] = wait }.ToJsonString()})";

    private static async Task<string?> PageOriginAsync(SpeechRecoveryObservation run, DevToolsSession page)
    {
        // During a navigation the evaluation finds no context and returns no value; the caller polls again.
        string origin = await run.EvaluateAsync(page, "location.origin", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        return JsonNode.Parse(origin) is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }

    private static async Task<ReadyAddress> NextAddressAsync(ChannelReader<ReadyAddress> ready, Uri previous)
    {
        while (true)
        {
            ReadyAddress next = await ready.ReadAsync().ConfigureAwait(false);
            if (next.Address != previous)
            {
                return next;
            }
        }
    }

    private static async Task UntilAsync(TimeProvider clock, Func<Task<bool>> condition, TimeSpan limit, string failure)
    {
        long started = clock.GetTimestamp();
        while (!await condition().ConfigureAwait(false))
        {
            if (clock.GetElapsedTime(started) > limit)
            {
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"{failure} within {limit.TotalSeconds:F0} s."));
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), clock).ConfigureAwait(false);
        }
    }

    private static bool ConnectedTo(RecordingSpeechObserver observer, string origin) =>
        observer.Journal().Any(entry => string.Equals(entry?["body"]?["kind"]?.ToString(), "connected", StringComparison.Ordinal) && string.Equals(entry?["body"]?["details"]?["origin"]?.ToString(), origin, StringComparison.Ordinal));

    private static double HostMilliseconds(TimeProvider clock) => clock.GetTimestamp() * (1000.0 / clock.TimestampFrequency);

    /// <summary>One ready address the supervisor published, with the host milliseconds at which it did.</summary>
    /// <param name="Address">The attempt's address.</param>
    /// <param name="HostMs">The host time in milliseconds.</param>
    private sealed record ReadyAddress(Uri Address, double HostMs);

    /// <summary>
    /// The parts of a recovery run the steps beside the desktop run use; none is released by the run's disposal, and the
    /// application server attempts are released only after the steps have finished.
    /// </summary>
    /// <param name="Observed">What the steps observe.</param>
    /// <param name="Ready">The ready addresses the supervisor publishes.</param>
    /// <param name="Observer">The speech bridge's observer.</param>
    /// <param name="Host">The real application server attempts.</param>
    /// <param name="ObserversAttached">The gate the host's first attempt waits on, released once the page is observed.</param>
    /// <param name="IsBootShowOver">Whether the boot show has finished and its sound has played out.</param>
    private sealed record RecoverySteps(SpeechRecoveryObservation Observed, Channel<ReadyAddress> Ready, RecordingSpeechObserver Observer, RealApplicationHost Host, TaskCompletionSource ObserversAttached, Func<bool> IsBootShowOver);

    /// <summary>
    /// One recovery run's parts: the recorded mixer output, the stub engine and the bridge's observer, which it puts on the
    /// run's layer with the production page speech, the registered supervisor over real server attempts, and what the steps
    /// observed; it writes the evidence file exactly once.
    /// </summary>
    private sealed class SpeechRecoveryRun : IDisposable
    {
        private readonly string _output;
        private readonly FakeMixerOutput _speakers = new(record: true, missedSlots: LinuxMissedSlots);
        private int _written;

        /// <summary>
        /// Initializes a new instance of the <see cref="SpeechRecoveryRun"/> class: the recorded mixer output, the stub engine,
        /// the bridge's observer, the production page speech and the real server attempts go on the run's layer, and the
        /// session is the registered supervisor over them. The run measures real time on the real clock.
        /// </summary>
        internal SpeechRecoveryRun(string output, TestLayer t)
        {
            _output = output;
            TimeProvider clock = ServiceLookup.Get<TimeProvider>();
            BaseDirectory = ServiceLookup.Get<IEnvironment>().GetBaseDirectory();
            Observed = new SpeechRecoveryObservation();
            Host = RealApplicationHost.Create(clock, ObserversAttached.Task);
            t.Use<IMixerOutput>(_speakers)
                .Use<ISpeechEngine>(Engine)
                .Use<ISpeechBridgeObserver>(Observer)
                .Use<IApplicationHost>(Host)
                .Shared<IPageSpeech>(_ => new PageSpeech());
            Session = ServiceLookup.Get<ApplicationSessionMaker>()(address => Ready.Writer.TryWrite(new ReadyAddress(address, HostMilliseconds(clock))), null);
        }

        internal string BaseDirectory { get; }

        /// <summary>Gets the gate the host's attempts wait on: completed once the page's DevTools session observes navigations.</summary>
        internal TaskCompletionSource ObserversAttached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the boot show's end, completed by the run's start timeline.</summary>
        internal TaskCompletionSource ShowFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal StubSpeechEngine Engine { get; } = new();

        internal RecordingSpeechObserver Observer { get; } = new();

        internal SpeechRecoveryObservation Observed { get; }

        internal RealApplicationHost Host { get; }

        internal IApplicationSession Session { get; }

        internal Channel<ReadyAddress> Ready { get; } = Channel.CreateUnbounded<ReadyAddress>();

        internal string DesktopStatistics { get; set; } = string.Empty;

        /// <summary>Gets the parts the steps beside the desktop run use.</summary>
        internal RecoverySteps Steps => new(Observed, Ready, Observer, Host, ObserversAttached, () => BootAudio.Over(ShowFinished.Task));

        public void Dispose()
        {
            Engine.Dispose();
            _speakers.Dispose();
        }

        /// <summary>Stops the supervisor and releases every server attempt, each within its bound.</summary>
        /// <returns>Why the release failed, or null.</returns>
        internal string? Release()
        {
            // The desktop stopped the session before closing the browser; its last attempt is released within its bound.
            Session.RequestStop();
            if (!Session.Stopped.Wait(TimeSpan.FromSeconds(10)))
            {
                return "the supervisor did not stop within 10 s";
            }

            return Host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10)) ? null : "the application server attempts were not released within 10 s";
        }

        /// <summary>The watchdog's end of a stuck run: the evidence is written, then the child ends.</summary>
        internal void Abandon()
        {
            string failure = $"watchdog: the run did not finish within {SpeechRecoveryWatchdog.TotalSeconds:F0} s; last stage: {Observed.LastStage}";
            if (Write(failure) is not null)
            {
                ServiceLookup.Get<IEnvironment>().FailFast(failure);
            }
        }

        /// <summary>Evaluates the verdicts and writes the evidence file, once; a later call writes nothing.</summary>
        /// <param name="failure">Why the run ended early, or null.</param>
        /// <returns>The report written, or null if it had already been written.</returns>
        internal JsonObject? Write(string? failure)
        {
            if (Interlocked.Exchange(ref _written, 1) != 0)
            {
                return null;
            }

            JsonObject report = SpeechRecoveryVerdicts.Evaluate(Verdicts(failure));
            report["run"] = Facts();
            report["relay"] = new JsonObject
            {
                ["journal"] = Observer.Journal(),
                ["dispatches"] = new JsonArray([.. Observer.Dispatches.Select(dispatch => dispatch.ToJson())]),
            };
            ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(_output);
            ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(_output, SpeechRecoveryEvidence), report.ToJsonString(IndentedJson));
            return report;
        }

        private SpeechRecoveryVerdicts.Run Verdicts(string? failure)
        {
            FakeMixerOutput.RecordedMix mix = _speakers.Recorded();
            IReadOnlyList<JsonNode> pageEvents = Observed.PageEvents;
            return new SpeechRecoveryVerdicts.Run
            {
                Plans = Engine.Plans,
                RequestIds = [.. Engine.Requests.Select(request => request.Id)],
                Journal = Observer.Journal(),
                Dispatches = Observer.Dispatches,
                Packets = mix.Packets,
                PacketTimes = mix.Times,
                RenderedTimes = mix.RenderedTimes,
                PageLog = SpeechRecoveryVerdicts.ReadPageLog(pageEvents),
                Navigations = SpeechRecoveryVerdicts.MainFrameNavigations(pageEvents),
                DevToolsCommands = Observed.Commands,
                FirstAddress = Observed.FirstAddress,
                SecondAddress = Observed.SecondAddress,
                FinalPageUrl = Observed.FinalPageUrl,
                BootShowOverMs = Observed.BootShowOverMs,
                InducedMs = Observed.InducedMs,
                StoppedMs = Observed.StoppedMs,
                SecondReadyMs = Observed.SecondReadyMs,
                WorkerEvents = Observed.WorkerEvents,
                WorkerTarget = Observed.WorkerTarget,
                ExpectedOrigin = SpeechExtension.Origin,
                InterruptedText = InterruptedText,
                SubsequentText = SubsequentText,
                MixerFailure = ServiceLookup.Get<MixerCore>().Failure,
                Failure = failure,
            };
        }

        private JsonObject Facts() => new()
        {
            ["desktop"] = "the real DesktopRun over the LinuxDesktopHost and its ApplicationPageFollower, over the real ApplicationSupervisor of real ApplicationServer attempts",
            ["outage"] = "RealApplicationHost.Attempt.StopUnderneathAsync() on the first attempt: its host stops (listener closed, ApplicationStopping fired), and the supervisor's watch replaces it",
            ["bridge"] = "production PageSpeech/SpeechBridge attached through IApplicationSession.Attach, with the test-only stub engine",
            ["extensionDirectory"] = Path.Combine(BaseDirectory, SpeechExtension.DirectoryName),
            ["pulseServer"] = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("PULSE_SERVER"),
            ["attemptsStarted"] = Host.Started,
            ["desktopStatistics"] = DesktopStatistics,
            ["engineCancels"] = Engine.Cancels,
            ["engineDisposed"] = Engine.Disposed,
            ["speechFramesQueued"] = ServiceLookup.Get<MixerCore>().SpeechFramesQueued,
            ["speechFramesMixed"] = ServiceLookup.Get<MixerCore>().SpeechFramesMixed,
            ["speakerCycles"] = _speakers.Cycles,
            ["stages"] = new JsonArray([.. Observed.Stages.Select(stage => JsonValue.Create(stage))]),
        };
    }

    /// <summary>What the recovery scenario observed, filled in by its steps and read by the evidence writer on any thread.</summary>
    private sealed class SpeechRecoveryObservation()
    {
        private readonly Lock _gate = new();
        private readonly List<string> _commands = [];
        private readonly List<string> _stages = [];
        private IReadOnlyList<JsonNode> _pageEvents = [];

        internal Uri? FirstAddress { get; set; }

        internal Uri? SecondAddress { get; set; }

        internal double? BootShowOverMs { get; set; }

        internal double? InducedMs { get; set; }

        internal double? StoppedMs { get; set; }

        internal double? SecondReadyMs { get; set; }

        internal string? FinalPageUrl { get; set; }

        internal IReadOnlyList<JsonNode>? WorkerEvents { get; set; }

        internal string WorkerTarget { get; set; } = "not attempted";

        internal string? Failure { get; private set; }

        internal IReadOnlyList<JsonNode> PageEvents
        {
            get
            {
                lock (_gate)
                {
                    return _pageEvents;
                }
            }

            set
            {
                lock (_gate)
                {
                    _pageEvents = value;
                }
            }
        }

        internal IReadOnlyList<string> Commands
        {
            get
            {
                lock (_gate)
                {
                    return [.. _commands];
                }
            }
        }

        internal IReadOnlyList<string> Stages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _stages];
                }
            }
        }

        internal string LastStage
        {
            get
            {
                lock (_gate)
                {
                    return _stages.Count > 0 ? _stages[^1] : "(none)";
                }
            }
        }

        internal void Stage(string text)
        {
            lock (_gate)
            {
                _stages.Add(text);
            }

            FixtureChildProcess.Stage(text);
        }

        internal void Fail(string failure)
        {
            Failure ??= failure;
            Stage("step failed: " + failure);
        }

        internal void Command(string method)
        {
            lock (_gate)
            {
                _commands.Add(method);
            }
        }

        internal async Task<JsonNode> SendAsync(DevToolsSession page, string method)
        {
            Command(method);
            JsonNode reply = await page.SendAsync(method, [], RecoveryStepLimit).ConfigureAwait(false);
            PageEvents = page.Events;
            return reply;
        }

        internal async Task<string> EvaluateAsync(DevToolsSession page, string expression, TimeSpan timeout)
        {
            Command("Runtime.evaluate");
            string value = await page.EvaluateAsync(expression, timeout).ConfigureAwait(false);
            PageEvents = page.Events;
            return value;
        }
    }
}
