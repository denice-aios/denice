// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Denice.Scripting.Run;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Diagnostics display, recorded on an OS's GPU fixture: the real desktop run over the real application supervisor and
/// server, with the slice's Diagnostics script (<see cref="Script"/>) driving the real screen page over the screen channel
/// as a launched script does. The cards' facts come from the machine's facts, which the fixture's test services give
/// (<see cref="SampleMachine"/>); the script opens Diagnostics (it slides into Golden Right after the hidden warm-up), then
/// shows the OS card and the CPU card, each answered once its entrance ends. At each of those answers, before the step
/// that asked ends, the page's own elements are read through the browser's debugging port
/// (<see cref="ObservedDisplay"/>): both cards stay, the runner lists the script's steps with the running one current, a
/// logo with no caption is refused, and Credits opens and Escape closes it; then the script's <c>card-observations</c>
/// completes.
/// </summary>
internal static class DiagnosticsSlice
{
    /// <summary>The fixture scenario's name on every OS.</summary>
    internal const string Scenario = "diagnostics";

    /// <summary>
    /// The slice's Diagnostics script (the specification's DiagnosticsSlice document): open, the OS card, the CPU card, 20 s,
    /// the observer's evidence, then the application's stop.
    /// </summary>
    internal const string Script = """
        language: denice-script/1
        run:
        - call:
            action: diagnostics.open
        - call:
            action: diagnostics.show
            with:
              card: os
        - call:
            action: diagnostics.show
            with:
              card: cpu
        - call:
            action: pause
            with:
              seconds: 20
        - call:
            action: fixture.wait
            with:
              name: card-observations
              timeout: 30
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>What Diagnostics shows, read from the page's own elements.</summary>
    private const string StateScript = "(() => { const d = document.querySelector('.dn-display'), v = document.querySelector('.dn-dg-view');"
        + " const steps = [...document.querySelectorAll('.dn-dg-list li')];"
        + " return { mode: document.querySelector('.dn-shell').dataset.mode || null, away: d ? d.classList.contains('is-away') : null,"
        + " x: d ? d.getBoundingClientRect().left : null, width: innerWidth, density: v ? v.dataset.density : null,"
        + " cards: [...document.querySelectorAll('.dn-dg-head')].map((c) => c.getAttribute('aria-label')),"
        + " entering: document.querySelectorAll('.dn-dg-head[data-enter]').length,"
        + " steps: steps.map((s) => s.dataset.state), commands: steps.map((s) => s.querySelector('.dn-dg-list-cmd').textContent),"
        + " current: steps.findIndex((s) => s.getAttribute('aria-current') === 'step'),"
        + " runner: !!(v && v.querySelector('.dn-dg-runner')) }; })()";

    /// <summary>A logo with no caption is drawn by no card: the card throws.</summary>
    private const string UncaptionedScript = "(() => { try { window.DeniceUI.HeadCard({ density: 'golden', head: { logo: { src: '/screen/icons/os/apple.svg' },"
        + " title: 'macOS', sub: null, line2: [], line2Title: null, line3: [] } }); return 'drawn'; } catch (e) { return e.message; } })()";

    /// <summary>Credits opens from its button and Escape closes it, giving the button back its focus.</summary>
    private const string CreditsScript = "(() => { const b = document.querySelector('.dn-dg-credits-button'), p = document.querySelector('.dn-dg-credits');"
        + " b.click(); const open = p.dataset.open, expanded = b.getAttribute('aria-expanded'),"
        + " captions = [...p.querySelectorAll('img')].map((i) => i.alt);"
        + " b.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));"
        + " return { open, expanded, captions, closed: p.dataset.open, focused: document.activeElement === b }; })()";

    /// <summary>
    /// What the page's open is waiting for, logged while the open goes unanswered: the display's hidden warm-up (data-warm),
    /// whether the button is pressed and the display away, and the display's slide (its transition, transform and running
    /// animations), with the page's visibility and motion preference.
    /// </summary>
    private const string OpenWaitScript = "(() => { const s = document.querySelector('.dn-shell'), d = document.querySelector('.dn-display'),"
        + " b = " + ScreenSlice.Diagnostics + ", c = getComputedStyle(d);"
        + " return { warm: s.dataset.warm, warming: !!document.querySelector('.is-warming'), animated: s.classList.contains('is-animated'),"
        + " pressed: b && b.getAttribute('aria-pressed'), away: d.classList.contains('is-away'), transition: c.transition, transform: c.transform,"
        + " animations: d.getAnimations().map((x) => x.playState), visibility: document.visibilityState,"
        + " reduce: matchMedia('(prefers-reduced-motion: reduce)').matches }; })()";

    /// <summary>The reason the Windows OS card's update revision could not be read, in <see cref="UnreadRevisionScript"/>.</summary>
    private const string UnreadRevision = "The registry has no UBR value.";

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(10);

    /// <summary>The script's step commands, as the runner lists them.</summary>
    private static readonly string[] Commands =
        ["diagnostics.open", "diagnostics.show card: os", "diagnostics.show card: cpu", "pause seconds: 20", "fixture.wait name: card-observations timeout: 30", "application.stop", "end"];

    /// <summary>How long the open may go unanswered before the page's state is logged, and again each time after.</summary>
    private static readonly TimeSpan OpenReport = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A Windows OS card whose update revision could not be read, from the machine facts through the wire to the page:
    /// the Unknown piece's text, its tooltip and the card's accessible name.
    /// </summary>
    private static string UnreadRevisionScript => "(() => { const facts = " + UnreadRevisionFacts() + ";"
        + " const card = window.DeniceUI.HeadCard({ density: 'golden', head: window.DeniceUI.osHead(facts.os) });"
        + " const unknown = card.el.querySelector('.dn-dg-unknown');"
        + " return { text: unknown ? unknown.textContent : null, tooltip: unknown ? unknown.title : null, name: card.el.getAttribute('aria-label') }; })()";

    /// <summary>Gets the sample machine's CPU card facts (<see cref="SampleMachine"/>), for the unread-revision card.</summary>
    private static CpuFacts SampleCpu { get; } = MachineCardFacts.Cpu(SampleMachine.Cpu);

    /// <summary>
    /// Runs the slice: the real application supervisor serves the screen with the screen channel attached while the
    /// fixture's desktop run records it, and the slice's script drives Diagnostics from the thump. Checks the run ended
    /// cleanly through the script, what the page showed at each answer, and that the boot show finished. The fixture checks
    /// the recording, boot show included, through <see cref="ScreenSlice.AssertRecorded"/>.
    /// </summary>
    /// <param name="layer">The fixture's layer, on which the slice puts the sample machine and its observed display.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stage">Logs a fixture stage; it also carries the start's timeline lines, counted from here as main.</param>
    /// <param name="run">Runs the OS's desktop over the application, recording on the start's timeline, with the browser's
    /// debugging port at <see cref="ScreenSlice.DebugPort"/>, returning its exit code.</param>
    /// <param name="statistics">Reads the run's frame statistics, logged before anything is checked.</param>
    /// <returns>What the run showed of its start, for the recording's boot-show checks.</returns>
    internal static BootSeen Run(TestLayer layer, TimeProvider clock, Action<string> stage, Func<IApplicationSession, IStartupTimeline, int> run, Func<string> statistics)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(run);
        var timeline = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        using var observer = new Observer(clock, stage, stop.Token);
        using FixtureScript script = FixtureScript.Load(Script, new Dictionary<string, Task>(StringComparer.Ordinal) { ["card-observations"] = observer.Done }, clock);
        observer.Latest = () => script.Latest;
        _ = layer.Use<IMachineFacts>(new SampleMachine()).Wrap<IDiagnosticsDisplay>(display => new ObservedDisplay(display, observer));
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => stage("application page ready at " + address), null);
        using var release = application as IDisposable;
        script.Show(application, stage);
        IStartupTimeline startup = ScreenSlice.WatchStartup(clock, stage, timeline, script);
        stage("diagnostics run");
        int exit = run(application, startup);
        stage(statistics());
        stop.Cancel();
        Assert.Equal(0, exit);
        RunSnapshot end = script.Passed();
        Assert.Equal(Commands, end.Steps.Select(step => step.Command));
        AssertSeen(observer.Seen);
        return ScreenSlice.BootSeenIn(observer.Seen.Ready!, timeline);
    }

    /// <summary>The cards' facts, as the core sends them, for a Windows Server 2022 whose update revision could not be read.</summary>
    private static string UnreadRevisionFacts()
    {
        var noRelease = new MachineFact<string>(MachineFactState.NotApplicable, null);
        var os = new OperatingSystemFacts(
            new MachineFact<OperatingSystemType>(OperatingSystemType.Windows),
            new MachineFact<string>("Windows Server 2022"),
            noRelease,
            new MachineFact<string>("10.0.20348"),
            new MachineFact<string>("20348"),
            new MachineFact<int>(MachineFactState.Unknown, UnreadRevision),
            new MachineFact<string>("20348"));
        return MessageJson.Write(new DiagnosticsFacts(MachineCardFacts.Os(os), SampleCpu), ScreenJson.Default.DiagnosticsFacts).ToJsonString();
    }

    /// <summary>Checks what the page showed at each point the core reached.</summary>
    private static void AssertSeen(Seen seen)
    {
        string all = string.Join(" | ", seen.States.Select(state => state.ToJsonString())) + " | credits " + seen.Credits?.ToJsonString() + " | uncaptioned " + seen.Uncaptioned
            + " | unread revision " + seen.Revision?.ToJsonString();
        Assert.True(seen.Ready is not null && seen.States.Count == 3 && seen.Credits is not null, "The core did not reach the open, both cards and Credits: " + all);
        JsonNode open = seen.States[0];
        JsonNode os = seen.States[1];
        JsonNode cpu = seen.States[2];
        Assert.False((bool)open["away"]!, "Diagnostics opens the display. " + all);
        Assert.True((double)open["x"]! > (double)open["width"]! / 2, "The display is Golden Right's, on the right. " + all);
        Assert.Equal("golden", (string?)open["density"]);
        Assert.Empty(open["cards"]!.AsArray());
        Assert.Single(os["cards"]!.AsArray());
        Assert.StartsWith("Apple", (string?)os["cards"]![0], StringComparison.Ordinal);
        Assert.Equal(2, cpu["cards"]!.AsArray().Count);
        Assert.Equal((string?)os["cards"]![0], (string?)cpu["cards"]![0]);
        Assert.StartsWith("Intel", (string?)cpu["cards"]![1], StringComparison.Ordinal);
        Assert.Equal(0, (int)cpu["entering"]!);
        Assert.True((bool)cpu["runner"]!, "The runner shows under the cards in Golden Right. " + all);
        Assert.Equal(["passed", "passed", "running", "waiting", "waiting", "waiting", "waiting"], cpu["steps"]!.AsArray().Select(state => (string?)state));
        Assert.Equal(seen.CpuSteps, cpu["steps"]!.AsArray().Select(state => (string?)state));
        Assert.Equal(Commands, cpu["commands"]!.AsArray().Select(command => (string?)command));
        Assert.Equal(2, (int)cpu["current"]!);
        Assert.Equal("HeadCard: a logo needs its caption", seen.Uncaptioned);
        JsonNode revision = seen.Revision ?? throw new InvalidOperationException("The unread update revision was not drawn: " + all);
        Assert.Equal("UBR Unknown", (string?)revision["text"]);
        Assert.Equal("UBR: " + UnreadRevision, (string?)revision["tooltip"]);
        Assert.Contains("UBR Unknown (UBR: " + UnreadRevision + ")", (string?)revision["name"], StringComparison.Ordinal);
        JsonNode credits = seen.Credits!;
        Assert.Equal("true", (string?)credits["open"]);
        Assert.Equal("true", (string?)credits["expanded"]);
        Assert.All(credits["captions"]!.AsArray(), caption => Assert.False(string.IsNullOrWhiteSpace((string?)caption), "Every logo in Credits has its caption. " + all));
        Assert.Equal("false", (string?)credits["closed"]);
        Assert.True((bool)credits["focused"]!, "Escape gives the Credits button its focus back. " + all);
    }

    /// <summary>What the page showed at each of the display's answers.</summary>
    private sealed class Seen
    {
        /// <summary>Gets or sets the run's step states, as the script's own snapshot had them, when the CPU card was answered.</summary>
        internal IReadOnlyList<string> CpuSteps { get; set; } = [];

        /// <summary>Gets or sets the screen's first state, before Diagnostics opens.</summary>
        internal JsonNode? Ready { get; set; }

        internal List<JsonNode> States { get; } = [];

        internal JsonNode? Credits { get; set; }

        internal string? Uncaptioned { get; set; }

        internal JsonNode? Revision { get; set; }
    }

    /// <summary>
    /// The page's observer: its debugging session, attached as the run starts, and what it read at each of the display's
    /// answers; <see cref="Done"/> is the script's <c>card-observations</c>, completed once the CPU card's evidence and
    /// Credits are read, and failed when reading fails.
    /// </summary>
    private sealed class Observer : IDisposable
    {
        private readonly TimeProvider _clock;
        private readonly Action<string> _stage;
        private readonly CancellationToken _stop;
        private readonly Task<DevToolsSession> _session;
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Observer(TimeProvider clock, Action<string> stage, CancellationToken stop)
        {
            _clock = clock;
            _stage = stage;
            _stop = stop;
            _session = Task.Run(() => AttachAsync(clock, stop), stop);
        }

        internal Task Done => _done.Task;

        internal Seen Seen { get; } = new();

        internal Func<RunSnapshot?> Latest { get; set; } = () => null;

        public void Dispose()
        {
            if (_session.IsCompletedSuccessfully)
            {
                _session.Result.Dispose();
            }
        }

        // Before the open: the screen's first state, and the designed motion shown; then the open, logged while unanswered.
        internal async Task ObserveOpenAsync(IDiagnosticsDisplay display, CancellationToken cancellation)
        {
            await Observe(async session =>
            {
                JsonNode ready = await ScreenSlice.WaitForScreenAsync(session, _clock, _stop).ConfigureAwait(false);
                Seen.Ready = ready;
                await ScreenSlice.ShowDesignedMotionAsync(session, ready, _stage).ConfigureAwait(false);
                await OpenLoggedAsync(display, session, _clock, _stage, cancellation).ConfigureAwait(false);
                Seen.States.Add(await ReadAsync(session, _stage, "open").ConfigureAwait(false));
            }).ConfigureAwait(false);
        }

        // After a card's entrance: the page's state; after the CPU card's, the runner as the script's snapshot has it, the
        // uncaptioned logo, the unread revision and Credits, then card-observations is done.
        internal async Task ObserveShownAsync(DiagnosticsCard card)
        {
            await Observe(async session =>
            {
                if (card == DiagnosticsCard.Os)
                {
                    Seen.States.Add(await ReadAsync(session, _stage, "OS card").ConfigureAwait(false));
                    return;
                }

                Seen.CpuSteps = [.. (Latest()?.Steps ?? []).Select(step => JsonNamingPolicy.CamelCase.ConvertName(step.State.ToString()))];
                Seen.States.Add(await ReadAsync(session, _stage, "CPU card").ConfigureAwait(false));
                Seen.Uncaptioned = JsonNode.Parse(await session.EvaluateAsync(UncaptionedScript, Step).ConfigureAwait(false))?.GetValue<string>();
                Seen.Revision = JsonNode.Parse(await session.EvaluateAsync(UnreadRevisionScript, Step).ConfigureAwait(false));
                Seen.Credits = JsonNode.Parse(await session.EvaluateAsync(CreditsScript, Step).ConfigureAwait(false));
                _stage("credits: " + Seen.Credits?.ToJsonString());
                _ = _done.TrySetResult();
            }).ConfigureAwait(false);
        }

        // Opens Diagnostics, logging what the page's open is waiting for each time it goes unanswered for OpenReport.
        private static async Task OpenLoggedAsync(IDiagnosticsDisplay display, DevToolsSession session, TimeProvider clock, Action<string> stage, CancellationToken cancellation)
        {
            Task opening = display.OpenAsync(cancellation);
            while (await Task.WhenAny(opening, Task.Delay(OpenReport, clock, cancellation)).ConfigureAwait(false) != opening && !cancellation.IsCancellationRequested)
            {
                stage("open unanswered; the page: " + await session.EvaluateAsync(OpenWaitScript, Step).ConfigureAwait(false));
            }

            await opening.ConfigureAwait(false);
        }

        private static async Task<DevToolsSession> AttachAsync(TimeProvider clock, CancellationToken stop)
        {
            while (true)
            {
                if (await ScreenSlice.TryAttachAsync(clock).ConfigureAwait(false) is { } session)
                {
                    return session;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), clock, stop).ConfigureAwait(false);
            }
        }

        private static async Task<JsonNode> ReadAsync(DevToolsSession session, Action<string> stage, string name)
        {
            JsonNode state = JsonNode.Parse(await session.EvaluateAsync(StateScript, Step).ConfigureAwait(false))
                ?? throw new InvalidOperationException("The screen's elements are gone.");
            stage(name + ": " + state.ToJsonString());
            return state;
        }

        // Reads through the page's session; a failure fails card-observations and the step that asked.
        private async Task Observe(Func<DevToolsSession, Task> read)
        {
            try
            {
                await read(await _session.ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _stage("diagnostics observation stopped: " + error.Message);
                _ = _done.TrySetException(error);
                throw;
            }
        }
    }

    /// <summary>
    /// The script's Diagnostics display as the slice observes it: the real display, with the page read at each of its
    /// answers before the step that asked ends, so what is read never races the next step.
    /// </summary>
    private sealed class ObservedDisplay(IDiagnosticsDisplay display, Observer observer) : IDiagnosticsDisplay
    {
        public Task OpenAsync(CancellationToken cancellation) => observer.ObserveOpenAsync(display, cancellation);

        public Task CloseAsync(CancellationToken cancellation) => display.CloseAsync(cancellation);

        public async Task ShowAsync(DiagnosticsCard card, string? message, CancellationToken cancellation)
        {
            await display.ShowAsync(card, message, cancellation).ConfigureAwait(false);
            await observer.ObserveShownAsync(card).ConfigureAwait(false);
        }

        public Task DrawnAsync(CancellationToken cancellation) => display.DrawnAsync(cancellation);
    }

    /// <summary>
    /// The fixture's machine, as the machine facts give it to the cards: macOS 26.6.2 (25G83) Tahoe on Darwin 25.6.0, and
    /// an Intel Core i9-9980HK of 8 cores whose thread count the fixture leaves unread, to show an Unknown fact's reason.
    /// </summary>
    private sealed class SampleMachine : IMachineFacts
    {
        public OperatingSystemFacts OperatingSystem { get; } = new(
            new MachineFact<OperatingSystemType>(OperatingSystemType.MacOS),
            new MachineFact<string>("macOS"),
            new MachineFact<string>("Tahoe"),
            new MachineFact<string>("26.6.2"),
            new MachineFact<string>("25G83"),
            MachineFact.NotApplicable<int>(),
            new MachineFact<string>("25.6.0"));

        public ProcessorFacts Processor => Cpu;

        public MachineFact<string> ModelId { get; } = MachineFact.NotApplicable<string>();

        /// <summary>Gets the machine's processor facts.</summary>
        internal static ProcessorFacts Cpu { get; } = new(
            new MachineFact<Architecture>(Architecture.X64),
            new MachineFact<Architecture>(Architecture.X64),
            new MachineFact<string>("GenuineIntel"),
            new MachineFact<string>("Intel"),
            MachineFact.NotApplicable<string>(),
            new MachineFact<string>("Core i9-9980HK"),
            new MachineFact<int>(8),
            MachineFact.Unknown<int>("the fixture leaves it unread"),
            MachineFact.NotApplicable<int>(),
            MachineFact.NotApplicable<int>());
    }
}
