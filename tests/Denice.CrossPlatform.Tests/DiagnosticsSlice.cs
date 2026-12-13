// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.Engine.Diagnostics;
using Denice.Engine.Messages;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Diagnostics display, recorded on an OS's GPU fixture: the real desktop run over the real application supervisor and
/// server, with the core driving the real screen page over the screen channel. The core sends the cards' facts and the
/// run's snapshots, asks the screen to open Diagnostics (it slides into Golden Right after the hidden warm-up), then to
/// show the OS card and the CPU card, each answered once its entrance ends. The page's own elements are read through the
/// browser's debugging port: both cards stay, the runner lists the three steps with the running one current, a logo with
/// no caption is refused, and Credits opens and Escape closes it.
/// </summary>
internal static class DiagnosticsSlice
{
    /// <summary>The fixture scenario's name on every OS.</summary>
    internal const string Scenario = "diagnostics";

    /// <summary>The run's length from the first application page: the open, both cards, the run's end and Credits.</summary>
    internal const double RunSeconds = 20;

    /// <summary>What Diagnostics shows, read from the page's own elements.</summary>
    private const string StateScript = "(() => { const d = document.querySelector('.dn-display'), v = document.querySelector('.dn-dg-view');"
        + " const steps = [...document.querySelectorAll('.dn-dg-list li')];"
        + " return { mode: document.querySelector('.dn-shell').dataset.mode || null, away: d ? d.classList.contains('is-away') : null,"
        + " x: d ? d.getBoundingClientRect().left : null, width: innerWidth, density: v ? v.dataset.density : null,"
        + " cards: [...document.querySelectorAll('.dn-dg-head')].map((c) => c.getAttribute('aria-label')),"
        + " entering: document.querySelectorAll('.dn-dg-head[data-enter]').length,"
        + " steps: steps.map((s) => s.dataset.state), current: steps.findIndex((s) => s.getAttribute('aria-current') === 'step'),"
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

    /// <summary>Gets sample facts: an Apple OS and an Intel CPU, with one fact unknown to show its reason.</summary>
    private static DiagnosticsFacts SampleFacts { get; } = new(
        new OsFacts(CardFact.Known("macOS 26"), CardFact.Known("26.6.2 (25G83)"), CardFact.Known("Darwin 25.6.0"), LogoBrand.Apple, Release: CardFact.Known("Tahoe")),
        new CpuFacts(CardFact.Known("Intel"), CardFact.Known("Core i9-9980HK"), CardFact.Known("8"), CardFact.Missing("the fixture leaves it unread"), CardFact.Known("x64"), LogoBrand.Intel));

    /// <summary>
    /// Runs the slice: the real application supervisor serves the screen with the screen channel attached while the
    /// fixture's desktop run records it, and the core drives Diagnostics. Checks the run ended cleanly and what the page
    /// showed, and that the boot show finished. The fixture checks the recording, boot show included, through
    /// <see cref="ScreenSlice.AssertRecorded"/>.
    /// </summary>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="token">The screen channel's secret.</param>
    /// <param name="stage">Logs a fixture stage; it also carries the start's timeline lines, counted from here as main.</param>
    /// <param name="run">Runs the OS's desktop over the application, recording on the start's timeline, for <see cref="RunSeconds"/>
    /// with the browser's debugging port at <see cref="ScreenSlice.DebugPort"/>, returning its exit code.</param>
    /// <param name="statistics">Reads the run's frame statistics, logged before anything is checked.</param>
    /// <returns>What the run showed of its start, for the recording's boot-show checks.</returns>
    internal static BootSeen Run(TimeProvider clock, string token, Action<string> stage, Func<IApplicationSession, IStartupTimeline, int> run, Func<string> statistics)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(run);
        var timeline = new ConcurrentQueue<string>();
        IStartupTimeline startup = ScreenSlice.WatchStartup(clock, stage, timeline);
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => stage("application page ready at " + address), null);
        using var release = application as IDisposable;
        ScreenChannel channel = ScreenChannel.Create(token, line => stage("screen channel: " + line));
        using IDisposable attached = application.Attach(channel.Endpoint());
        using var stop = new CancellationTokenSource();
        Task<Seen> driving = Task.Run(() => DriveAsync(DiagnosticsScreen.Create(channel), clock, stage, stop.Token));
        stage("diagnostics run");
        int exit = run(application, startup);
        stage(statistics());
        stop.Cancel();
        Seen seen = driving.WaitAsync(TimeSpan.FromSeconds(30), clock).GetAwaiter().GetResult();
        Assert.Equal(0, exit);
        AssertSeen(seen);
        return ScreenSlice.BootSeenIn(seen.Ready!, timeline);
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
        return MessageJson.Write(new DiagnosticsFacts(MachineCardFacts.Os(os), SampleFacts.Cpu), ScreenJson.Default.DiagnosticsFacts).ToJsonString();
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
        Assert.Equal(["passed", "passed", "running"], cpu["steps"]!.AsArray().Select(state => (string?)state));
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

    /// <summary>
    /// Drives Diagnostics as the core: the facts and the first snapshot, then open, the OS card and the CPU card, each step
    /// read from the page once the screen has answered. The run's end stops it; what was seen so far is checked.
    /// </summary>
    private static async Task<Seen> DriveAsync(DiagnosticsScreen diagnostics, TimeProvider clock, Action<string> stage, CancellationToken stop)
    {
        var seen = new Seen();
        try
        {
            diagnostics.ShowFacts(SampleFacts);
            diagnostics.ShowRun(Snapshot(0));
            using DevToolsSession session = await AttachAsync(clock, stop).ConfigureAwait(false);
            JsonNode ready = await ScreenSlice.WaitForScreenAsync(session, clock, stop).ConfigureAwait(false);
            seen.Ready = ready;
            await ScreenSlice.ShowDesignedMotionAsync(session, ready, stage).ConfigureAwait(false);
            await OpenAsync(diagnostics, session, clock, stage, stop).ConfigureAwait(false);
            seen.States.Add(await ReadAsync(session, stage, "open").ConfigureAwait(false));
            diagnostics.ShowRun(Snapshot(1));
            await diagnostics.ShowAsync(DiagnosticsCard.Os, message: null, stop).ConfigureAwait(false);
            seen.States.Add(await ReadAsync(session, stage, "OS card").ConfigureAwait(false));
            diagnostics.ShowRun(Snapshot(2));
            await diagnostics.ShowAsync(DiagnosticsCard.Cpu, message: null, stop).ConfigureAwait(false);
            seen.States.Add(await ReadAsync(session, stage, "CPU card").ConfigureAwait(false));
            seen.Uncaptioned = JsonNode.Parse(await session.EvaluateAsync(UncaptionedScript, Step).ConfigureAwait(false))?.GetValue<string>();
            seen.Revision = JsonNode.Parse(await session.EvaluateAsync(UnreadRevisionScript, Step).ConfigureAwait(false));
            seen.Credits = JsonNode.Parse(await session.EvaluateAsync(CreditsScript, Step).ConfigureAwait(false));
            stage("credits: " + seen.Credits?.ToJsonString());
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or MessageException)
        {
            // The run ended first, or the page went away; what was seen so far is checked.
            stage("diagnostics drive stopped: " + error.Message);
        }

        return seen;
    }

    // Opens Diagnostics, logging what the page's open is waiting for each time it goes unanswered for OpenReport.
    private static async Task OpenAsync(DiagnosticsScreen diagnostics, DevToolsSession session, TimeProvider clock, Action<string> stage, CancellationToken stop)
    {
        Task opening = diagnostics.OpenAsync(stop);
        while (await Task.WhenAny(opening, Task.Delay(OpenReport, clock, stop)).ConfigureAwait(false) != opening && !stop.IsCancellationRequested)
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

    /// <summary>The run as the fixture's three steps stand with <paramref name="running"/> steps passed.</summary>
    private static DiagnosticsRun Snapshot(int running)
    {
        string[] commands = ["diagnostics.open", "diagnostics.show: os", "diagnostics.show: cpu"];
        string[] stages = ["Opening Diagnostics", "Showing the OS", "Showing the CPU"];
        RunStep[] steps = [.. commands.Select((command, index) => new RunStep(index + 1, command, StateOf(index, running), stages[index]))];
        return new DiagnosticsRun(new RunStatus(StepState.Running, stages[running]), steps);
    }

    private static StepState StateOf(int step, int running)
    {
        if (step < running)
        {
            return StepState.Passed;
        }

        return step == running ? StepState.Running : StepState.Waiting;
    }

    /// <summary>What the page showed as the core went.</summary>
    private sealed class Seen
    {
        /// <summary>Gets or sets the screen's first state, before Diagnostics opens.</summary>
        internal JsonNode? Ready { get; set; }

        internal List<JsonNode> States { get; } = [];

        internal JsonNode? Credits { get; set; }

        internal string? Uncaptioned { get; set; }

        internal JsonNode? Revision { get; set; }
    }
}
