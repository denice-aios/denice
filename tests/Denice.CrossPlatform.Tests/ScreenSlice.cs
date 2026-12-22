// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Desktop.Settings;
using Denice.Engine;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The screen's first slice, recorded on an OS's GPU fixture: the real desktop run over the real application supervisor and
/// server, showing the real screen page, with its run controlled by the slice's Diagnostics script (<see cref="Script"/>).
/// It starts in None, the orb alone; the Diagnostics button is pressed, and the Diagnostics display enters from the right
/// in Golden Right; it is pressed again, and the display leaves to the right, back to None. The script then waits for
/// those observations (<c>screen-observations</c>) and performs the synchronization marker: the page flashes white with a
/// tone, for the recording's sound-and-picture sync check (<see cref="AvSync"/>), and the script stops Denice. The presses
/// are mouse events sent into Chromium through the browser's debugging port (Input.dispatchMouseEvent at the button's
/// centre), not through the OS window. The recording is the run's own MP4, drawn and recorded at
/// <see cref="RecordingSize"/> off-screen whatever the OS's window, so every OS's video is the same size.
/// </summary>
internal static class ScreenSlice
{
    /// <summary>The fixture scenario's name on every OS.</summary>
    internal const string Scenario = "screen";

    /// <summary>The local debugging port the fixture presses the button through.</summary>
    internal const int DebugPort = 9227;

    /// <summary>The synchronization marker's name in the slice's script.</summary>
    internal const string SyncMarker = "screen-sync";

    /// <summary>
    /// The slice's Diagnostics script (the specification's ScreenSlice document): 17 s from the thump for None, Golden Right
    /// and None again, the driver's observations, the synchronization marker's flash and tone, then the application's stop.
    /// </summary>
    internal const string Script = """
        language: denice-script/1
        run:
        - call:
            action: pause
            with:
              seconds: 17
        - call:
            action: fixture.wait
            with:
              name: screen-observations
              timeout: 30
        - call:
            action: diagnostics.sync-marker
            with:
              name: screen-sync
              timeout: 10
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>Finds the Diagnostics button in the page, as script.</summary>
    internal const string Diagnostics = "document.querySelector('button[aria-label=\"Diagnostics\"]')";

    /// <summary>
    /// The one size every OS's screen fixtures record at (setting recording.size), as the diagnostics run does. Tim, #149:
    /// "Once they are the same size (and from now on they should stay so) we can then merge the together and make a composit
    /// showing denice on every OS."
    /// </summary>
    internal static readonly Size RecordingSize = new(1920, 1080);

    /// <summary>What the screen shows, read from its own elements: the Diagnostics button, the display and the orb slot.</summary>
    private const string StateScript = "(() => { const b = " + Diagnostics + ", d = document.querySelector('.dn-display'), o = document.querySelector('.dn-orb');"
        + " if (!b || !d || !o) return null; const r = b.getBoundingClientRect(), dr = d.getBoundingClientRect(), orb = o.getBoundingClientRect();"
        + " return { pressed: b.getAttribute('aria-pressed'), away: d.classList.contains('is-away'), button: { x: r.left + r.width / 2, y: r.top + r.height / 2 },"
        + " display: { x: dr.left, width: dr.width }, orb: { x: orb.left, y: orb.top, size: orb.width }, width: innerWidth, height: innerHeight,"
        + " speech: document.querySelectorAll('[data-region=\"speech\"]').length, reduce: matchMedia('(prefers-reduced-motion: reduce)').matches,"
        + " warm: document.querySelector('.dn-shell').dataset.warm }; })()";

    /// <summary>
    /// Starts sampling the move on every animation frame: milliseconds since the start, the orb slot's left edge and the
    /// display's left edge (its slide included), as the page lays them out.
    /// </summary>
    private const string MotionStartScript = "(() => { const o = document.querySelector('.dn-orb'), d = document.querySelector('.dn-display'), m = [], t0 = performance.mark('" + TraceSummary.MotionMark + "').startTime;"
        + " window.__deniceMotion = m; (function f() { if (window.__deniceMotion !== m) return;"
        + " m.push([Math.round(performance.now() - t0), Math.round(o.getBoundingClientRect().left * 10) / 10, Math.round(d.getBoundingClientRect().left * 10) / 10]);"
        + " requestAnimationFrame(f); })(); return true; })()";

    /// <summary>Stops sampling and returns the samples.</summary>
    private const string MotionStopScript = "(() => { const m = window.__deniceMotion; window.__deniceMotion = null; return m; })()";

    /// <summary>The fewest frames a move must show between its two ends to be a glide rather than a jump.</summary>
    private const int GlideFrames = 4;

    /// <summary>The states the slide is checked in: None, Golden Right and None again.</summary>
    private const int SlideStates = 3;

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// How long after a press the host's frame loop is described (<see cref="IPlatformDesktop.FrameTimeline"/>): the slide's
    /// glide of about 450 ms and the flash's first frames, with room for a stall that starts in them.
    /// </summary>
    private static readonly TimeSpan HostWindow = TimeSpan.FromMilliseconds(750);

    /// <summary>
    /// Gives a screen fixture's run its settings: the browser's debugging port at <see cref="DebugPort"/>, and the run
    /// recorded at <see cref="RecordingSize"/>.
    /// </summary>
    /// <param name="settings">The fixture layer's test settings (<see cref="TestLayer.Settings"/>).</param>
    internal static void Settings(TestSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _ = settings.Override(BrowserSettings.DebugPort, DebugPort).Override(RecordingSettings.Size, RecordingSize);
    }

    /// <summary>
    /// Runs the slice: the real application supervisor serves the screen while the fixture's desktop run records it and the
    /// slice's script runs from the thump; the Diagnostics button is pressed twice through the debugging port, which
    /// completes the script's <c>screen-observations</c>, and Chromium is traced through the script's synchronization
    /// marker. Checks the run ended cleanly through the script, and each state the screen reached. The fixture, which owns
    /// its desktop and services, checks the recording and prints its statistics.
    /// </summary>
    /// <param name="layer">The fixture's layer, whose run lines the slice taps.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stage">Logs a fixture stage; it also carries the start's timeline lines, counted from here as main.</param>
    /// <param name="run">Runs the OS's desktop over the application, recording on the start's timeline, with the browser's
    /// debugging port at <see cref="DebugPort"/>, returning its exit code.</param>
    /// <param name="statistics">Reads the run's frame statistics, logged before anything is checked.</param>
    /// <returns>What the run showed of its start, for the recording's boot-show checks.</returns>
    internal static BootSeen Run(TestLayer layer, TimeProvider clock, Action<string> stage, Func<IApplicationSession, IStartupTimeline, int> run, Func<string> statistics)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(run);
        RunLines lines = RunLines.Tap(layer);
        var timeline = new ConcurrentQueue<string>();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using FixtureScript script = FixtureScript.Load(Script, new Dictionary<string, Task>(StringComparer.Ordinal) { ["screen-observations"] = observed.Task }, clock);
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => stage("application page ready at " + address), null);
        using var release = application as IDisposable;
        script.Show(application, stage);
        IStartupTimeline startup = WatchStartup(clock, stage, timeline, script);
        using var stop = new CancellationTokenSource();
        var flash = new StrongBox<AvSync.Flash?>();

        var slideTrace = new StrongBox<IReadOnlyList<JsonNode>?>();
        Task<List<JsonNode>> presses = Task.Run(() => PressDiagnosticsTwiceAsync(clock, stage, lines, observed, flash, slideTrace, stop.Token));
        stage("screen run");
        int exit = run(application, startup);
        stage(statistics());
        stop.Cancel();
        List<JsonNode> states = presses.WaitAsync(TimeSpan.FromSeconds(30), clock).GetAwaiter().GetResult();
        foreach (JsonNode state in states.Where(state => state["pressedAt"] is not null))
        {
            state["host"] = HostFrames((long)state["pressedAt"]!);
            stage(state["press"] + " press: " + state["host"]);
        }

        SummarizeSlides(slideTrace.Value, clock, stage);

        // Each move's jumps and their causes, explained from the trace after the run like its summary, and held beside the
        // states, never in them: the states are printed by other checks' failures, which must not carry a jump's cause.
        var jumps = new List<IReadOnlyDictionary<int, string>>();
        for (int move = 0; move + 1 < states.Count; move++)
        {
            jumps.Add(ExplainJumps(states[move + 1], slideTrace.Value ?? [], move));
        }

        string? flashEvidence = null;
        if (flash.Value is { } flashed)
        {
            string host = HostFrames(flashed.PressedAt);
            stage("Flash press: " + host);
            flashEvidence = flashed.Path + " " + host;
        }

        Assert.Equal(0, exit);
        _ = script.Passed();
        AssertSlice(states, jumps);
        Assert.True(flashEvidence is not null, "The run ended before the page flashed with the tone for the sync check.");
        return BootSeenIn(states[0], timeline) with { FlashEvidence = flashEvidence };
    }

    /// <summary>
    /// Summarizes Chromium's trace of the two slides into the log, only once the run is over: summarizing it takes seconds
    /// on a busy runner (4 s for 140,000-180,000 trace events on the macOS runner), which inside the run held back the flash
    /// until the run's end had nearly come.
    /// </summary>
    /// <param name="trace">The slides' trace, or null when it did not arrive.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stage">Logs a fixture stage.</param>
    internal static void SummarizeSlides(IReadOnlyList<JsonNode>? trace, TimeProvider clock, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stage);
        if (trace is null)
        {
            return;
        }

        long summarizing = clock.GetTimestamp();
        foreach (string line in TraceSummary.Lines(trace, 25))
        {
            stage(line);
        }

        stage(string.Create(CultureInfo.InvariantCulture, $"trace summarized in {clock.GetElapsedTime(summarizing).TotalMilliseconds:F0} ms, after the run"));
    }

    /// <summary>
    /// Starts the run's timeline, keeping each of its lines for the boot-show checks as it logs them; its thump starts the
    /// slice's script.
    /// </summary>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stage">Logs a fixture stage; it also carries the timeline's lines, counted from here as main.</param>
    /// <param name="timeline">Receives the timeline's lines.</param>
    /// <param name="script">The slice's script, started at the thump.</param>
    /// <returns>The run's start timeline.</returns>
    internal static IStartupTimeline WatchStartup(TimeProvider clock, Action<string> stage, ConcurrentQueue<string> timeline, FixtureScript script)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(script);
        return script.Timeline(
            clock.GetTimestamp(),
            line =>
            {
                timeline.Enqueue(line);
                stage(line);
            },
            () => { });
    }

    /// <summary>Checks the boot show finished, and reads what the run showed of its start for the recording's checks.</summary>
    /// <param name="screen">A screen state read through <see cref="StateScript"/>: its window size is the content size.</param>
    /// <param name="timeline">The run's timeline lines, from <see cref="WatchStartup"/>.</param>
    /// <returns>What the run showed of its start.</returns>
    internal static BootSeen BootSeenIn(JsonNode screen, ConcurrentQueue<string> timeline)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(timeline);
        Assert.Contains(timeline, line => line.StartsWith("startup event=show-finished ms=", StringComparison.Ordinal));
        return new BootSeen(new SKSizeI((int)(double)screen["width"]!, (int)(double)screen["height"]!), BootRecording.EarliestReadySeconds([.. timeline]));
    }

    /// <summary>
    /// Shows the page no motion preference when the OS asks for reduced motion, under which the design jumps (SPEC 6): the
    /// recording is the designed motion.
    /// </summary>
    /// <param name="session">The page's debugging session.</param>
    /// <param name="ready">The screen's first state, from <see cref="WaitForScreenAsync"/>.</param>
    /// <param name="stage">Logs a fixture stage.</param>
    /// <returns>A task that completes once the page is shown the preference.</returns>
    internal static async Task ShowDesignedMotionAsync(DevToolsSession session, JsonNode ready, Action<string> stage)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(ready);
        ArgumentNullException.ThrowIfNull(stage);
        if ((bool)ready["reduce"]!)
        {
            stage("the OS asks for reduced motion; the page is shown no motion preference so the recording has the designed motion");
            var feature = new JsonObject { ["name"] = "prefers-reduced-motion", ["value"] = "no-preference" };
            _ = await session.SendAsync("Emulation.setEmulatedMedia", new JsonObject { ["features"] = new JsonArray(feature) }, Step).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until the screen's elements exist and the orb has a size.</summary>
    /// <param name="session">The page's debugging session.</param>
    /// <param name="clock">The fixture's real clock.</param>
    /// <param name="stop">Stops the wait when the run ends.</param>
    /// <returns>The screen's first state.</returns>
    internal static async Task<JsonNode> WaitForScreenAsync(DevToolsSession session, TimeProvider clock, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(session);
        while (true)
        {
            string value = await session.EvaluateAsync(StateScript, Step).ConfigureAwait(false);
            if (JsonNode.Parse(value) is JsonObject state && state["orb"]?["size"] is { } size && (double)size > 0)
            {
                return state;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), clock, stop).ConfigureAwait(false);
        }
    }

    /// <summary>Attaches to the application page (served over loopback HTTP, not the startup page's data URL); null until it is listed.</summary>
    /// <param name="clock">The fixture's real clock.</param>
    /// <returns>The session, or null.</returns>
    internal static async Task<DevToolsSession?> TryAttachAsync(TimeProvider clock)
    {
        try
        {
            return await DevToolsSession.AttachAsync(DebugPort, clock, IsApplicationPage, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Checks the run's recording finalized with encoded frames and carries the boot show, decoded with the OS's decoder:
    /// the orb shown during the mark beat and the Inviting sound around the jitter and through the opening
    /// (<see cref="BootRecording"/>). Prints its statistics, path and evidence.
    /// </summary>
    /// <param name="recording">The recorded MP4.</param>
    /// <param name="recordingError">The desktop's last recording error.</param>
    /// <param name="statistics">The desktop's last frame statistics.</param>
    /// <param name="seen">What the run showed of its start (<see cref="Run"/>).</param>
    /// <param name="decoder">The OS's recording decoder.</param>
    internal static void AssertRecorded(string recording, string? recordingError, string statistics, BootSeen seen, IRecordingDecoder decoder)
    {
        ArgumentNullException.ThrowIfNull(seen);
        IConsole console = ServiceLookup.Get<IConsole>();
        console.WriteLine(statistics);
        console.WriteLine("Recording artifact: " + recording);
        RecordingAssert.NoError(recordingError);
        byte[] bytes = ServiceLookup.Get<IFileReader>().ReadAllBytes(recording);
        Assert.True(bytes.Length > 1024, "The finalized recording must contain encoded frame data.");
        Mp4Track video = Assert.Single(Mp4Track.Read(bytes), track => string.Equals(track.Handler, "vide", StringComparison.Ordinal));
        Assert.True(video.Width == RecordingSize.Width && video.Height == RecordingSize.Height, "The recording is not at the one size every OS records at, " + RecordingSize + ": " + video);
        Assert.True(seen.Window.Width == RecordingSize.Width && seen.Window.Height == RecordingSize.Height, "The page was not laid out at the recording's size, one CSS pixel to one pixel: " + seen.Window);
        BootRecording.AssertMarkShown(decoder, recording, seen.Window, console.WriteLine);
        BootRecording.AssertSoundAtJitterAndOpen(decoder, recording, BootRecording.JitterSeconds(statistics, seen.EarliestReadySeconds, console.WriteLine), console.WriteLine);
    }

    /// <summary>
    /// Checks the run's recording as <see cref="AssertRecorded"/> does, then, when the run flashed with a tone (the screen
    /// slice does, the diagnostics slice does not), that sound and picture are in sync (<see cref="AvSync"/>).
    /// </summary>
    /// <param name="recording">The recorded MP4.</param>
    /// <param name="recordingError">The desktop's last recording error.</param>
    /// <param name="statistics">The desktop's last frame statistics.</param>
    /// <param name="seen">What the run showed of its start (<see cref="Run"/>).</param>
    /// <param name="decoder">The OS's recording decoder.</param>
    internal static void AssertRecordedInSync(string recording, string? recordingError, string statistics, BootSeen seen, IRecordingDecoder decoder)
    {
        AssertRecorded(recording, recordingError, statistics, seen, decoder);
        if (seen.FlashEvidence is { } flashEvidence)
        {
            AvSync.AssertInSync(decoder, recording, flashEvidence, ServiceLookup.Get<IConsole>().WriteLine);
        }
    }

    /// <summary>
    /// Explains each column of a move that jumped (fewer than <see cref="GlideFrames"/> frames between its two ends) from the
    /// move's trace (<see cref="TraceSummary.JumpCause"/>); a column that glided or did not move has none. The state is
    /// left as it was.
    /// </summary>
    /// <param name="state">A pressed state, with its move's samples as its <c>motion</c>.</param>
    /// <param name="trace">The trace of the moves.</param>
    /// <param name="move">Which move of the trace the state's is, from 0.</param>
    /// <returns>Each jumped column's cause, by column.</returns>
    internal static IReadOnlyDictionary<int, string> ExplainJumps(JsonNode state, IReadOnlyList<JsonNode> trace, int move)
    {
        ArgumentNullException.ThrowIfNull(state);
        double[][] samples = Samples(state);
        var jumps = new Dictionary<int, string>();
        foreach (int column in (int[])[1, 2])
        {
            if (samples.Length > 1 && Math.Abs(samples[^1][column] - samples[0][column]) > 1 && Glide(samples, column).Length < GlideFrames)
            {
                JumpTimes jump = Jump(samples, column);
                jumps[column] = TraceSummary.JumpCause(trace, move, jump.From, jump.To);
            }
        }

        return jumps;
    }

    /// <summary>
    /// Checks the three states: None with the display away and no speech region; Golden Right with the display in, on the
    /// right, and the orb moved left; None again with the display away and the orb back.
    /// </summary>
    private static void AssertSlice(List<JsonNode> states, List<IReadOnlyDictionary<int, string>> jumps)
    {
        Assert.True(states.Count == SlideStates, "The screen was not seen in None, Golden Right and None again: " + string.Join(" | ", states.Select(state => state.ToJsonString())));
        JsonNode none = states[0];
        JsonNode open = states[1];
        JsonNode closed = states[2];
        Assert.Equal("false", (string?)none["pressed"]);
        Assert.True((bool)none["away"]!, "At start the display is away: None, the orb alone.");
        Assert.Equal(0, (int)none["speech"]!);
        var window = new SKSizeI((int)(double)none["width"]!, (int)(double)none["height"]!);
        SKRect hostSlot = LayoutNumbers.Screen.NoneOrbSlot(window) ?? SKRect.Empty;
        Assert.True(
            Math.Abs(hostSlot.Left - (double)none["orb"]!["x"]!) < 0.5 && Math.Abs(hostSlot.Top - (double)none["orb"]!["y"]!) < 0.5 && Math.Abs(hostSlot.Width - (double)none["orb"]!["size"]!) < 0.5,
            "The host draws the orb from the first frame in the None slot it computes from the layout numbers, which must be the slot the screen lays out: host " + hostSlot + ", screen " + none.ToJsonString());
        Assert.Equal("true", (string?)open["pressed"]);
        Assert.False((bool)open["away"]!, "Diagnostics opens the empty display.");
        Assert.True((double)open["display"]!["x"]! > (double)open["width"]! / 2, "The display is Golden Right's, on the right: " + open.ToJsonString());
        Assert.True((double)open["orb"]!["x"]! < (double)none["orb"]!["x"]!, "The orb moves left in Golden Right.");
        Assert.Equal("false", (string?)closed["pressed"]);
        Assert.True((bool)closed["away"]!, "Diagnostics again moves the display away, back to None.");
        Assert.Equal((double)none["orb"]!["x"]!, (double)closed["orb"]!["x"]!);
        AssertGlideTogether(open, "Opening", jumps.ElementAtOrDefault(0));
        AssertGlideTogether(closed, "Closing", jumps.ElementAtOrDefault(1));
    }

    /// <summary>
    /// Describes the host's frame loop for <see cref="HostWindow"/> after a press, once the run has ended: whether the host
    /// held the page's frames then, and in which step (#195, #250).
    /// </summary>
    /// <param name="pressed">When the press was sent, a timestamp of the run's clock.</param>
    /// <returns>The description.</returns>
    private static string HostFrames(long pressed) => ServiceLookup.Get<IPlatformDesktop>().FrameTimeline(pressed, HostWindow);

    /// <summary>
    /// Checks a move glided: the orb and the display each pass through at least <see cref="GlideFrames"/> frames between
    /// their two ends, and their glides overlap in time, so the orb and the display move together. A failure gives the move's
    /// samples and the host's frame loop after the press, which says whether the host held the page's frames.
    /// </summary>
    private static void AssertGlideTogether(JsonNode state, string name, IReadOnlyDictionary<int, string>? jumps)
    {
        double[][] samples = Samples(state);
        string seen = name + " move: " + state["motion"]!.ToJsonString() + " " + (string?)state["host"];
        Assert.True(samples.Length > GlideFrames, seen);
        double[] orb = Between(samples, 1, seen, jumps);
        double[] display = Between(samples, 2, seen, jumps);
        Assert.True(orb[0] <= display[^1] && display[0] <= orb[^1], "The orb and the display do not move together. " + seen);
    }

    /// <summary>
    /// The times of the frames in which a column is strictly between its first and last values. A column that jumped fails
    /// with the jump's size, when it happened and its cause, which <see cref="ExplainJumps"/> found in the trace.
    /// </summary>
    private static double[] Between(double[][] samples, int column, string seen, IReadOnlyDictionary<int, string>? jumps)
    {
        double start = samples[0][column];
        double end = samples[^1][column];
        double[] times = Glide(samples, column);
        if (Math.Abs(end - start) > 1 && times.Length < GlideFrames)
        {
            double from = Jump(samples, column).From;
            string cause = jumps?.GetValueOrDefault(column) ?? "no cause found: the trace did not arrive";
            Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Column {column} jumped {Math.Abs(end - start):F0} px at {from:F0} ms: {cause}. It went from {start} to {end} in {times.Length} frames between. {seen}"));
        }

        Assert.True(Math.Abs(end - start) > 1, string.Create(CultureInfo.InvariantCulture, $"Column {column} did not move from {start}. {seen}"));
        return times;
    }

    private static double[][] Samples(JsonNode state) => [.. state["motion"]!.AsArray().Select(sample => sample!.AsArray().Select(value => (double)value!).ToArray())];

    /// <summary>The times of the frames in which a column is strictly between its first and last values.</summary>
    private static double[] Glide(double[][] samples, int column)
    {
        double start = samples[0][column];
        double end = samples[^1][column];
        return [.. samples.Where(sample => Math.Abs(sample[column] - start) > 1 && Math.Abs(sample[column] - end) > 1).Select(sample => sample[0])];
    }

    /// <summary>
    /// When a column jumped: the time of its last frame at its first value before it first reached its last value, and the
    /// time of that first frame at its last value, in ms from the move's start.
    /// </summary>
    private static JumpTimes Jump(double[][] samples, int column)
    {
        double start = samples[0][column];
        double end = samples[^1][column];
        int arrived = Array.FindIndex(samples, sample => Math.Abs(sample[column] - end) <= 1);
        int left = Array.FindLastIndex(samples, Math.Max(arrived, 0), sample => Math.Abs(sample[column] - start) <= 1);
        return new JumpTimes(samples[Math.Max(left, 0)][0], samples[Math.Max(arrived, 0)][0]);
    }

    /// <summary>
    /// Attaches to the application page, then records None, presses Diagnostics, records Golden Right, presses it again and
    /// records None, which completes the script's <c>screen-observations</c>; then traces Chromium through the script's
    /// synchronization marker. A session the browser closes, as a navigation may, is attached again; the run's end stops it.
    /// Observations that end short of the three states fail <c>screen-observations</c>, so the script fails rather than
    /// waiting out its timeout.
    /// </summary>
    /// <returns>The states read after each step, as far as the run got.</returns>
    private static async Task<List<JsonNode>> PressDiagnosticsTwiceAsync(TimeProvider clock, Action<string> stage, RunLines lines, TaskCompletionSource observed, StrongBox<AvSync.Flash?> flash, StrongBox<IReadOnlyList<JsonNode>?> slideTrace, CancellationToken stop)
    {
        List<JsonNode> states = [];
        try
        {
            while (states.Count == 0 && !stop.IsCancellationRequested)
            {
                DevToolsSession? session = await TryAttachAsync(clock).ConfigureAwait(false);
                if (session is null)
                {
                    continue;
                }

                using (session)
                {
                    try
                    {
                        slideTrace.Value = await StepThroughAsync(session, clock, stage, states, stop).ConfigureAwait(false);
                        _ = observed.TrySetResult();
                        flash.Value = await AvSync.TraceMarkerAsync(session, lines, SyncMarker, stage, clock, stop).ConfigureAwait(false);
                    }
                    catch (WebSocketException) when (states.Count < SlideStates)
                    {
                        // The page navigated or the browser closed the session; start again while the run lasts.
                        states.Clear();
                    }
                    catch (WebSocketException)
                    {
                        // The run's end closed the session after every state was read: the states are kept, and a flash
                        // that was not traced is reported as such.
                        return states;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended first; the states seen so far are checked.
        }
        finally
        {
            _ = observed.TrySetException(new InvalidOperationException("The screen was not seen in None, Golden Right and None again: " + string.Join(" | ", states.Select(state => state.ToJsonString()))));
        }

        return states;
    }

    private static async Task<IReadOnlyList<JsonNode>?> StepThroughAsync(DevToolsSession session, TimeProvider clock, Action<string> stage, List<JsonNode> states, CancellationToken stop)
    {
        JsonNode ready = await WaitForScreenAsync(session, clock, stop).ConfigureAwait(false);
        stage("ready: " + ready.ToJsonString());
        long waits = clock.GetTimestamp();
        for (int wait = 0; wait < 20; wait++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), clock, stop).ConfigureAwait(false);
        }

        stage(string.Create(CultureInfo.InvariantCulture, $"timer: 20 waits of 1 ms took {clock.GetElapsedTime(waits).TotalMilliseconds:F1} ms"));
        await ShowDesignedMotionAsync(session, ready, stage).ConfigureAwait(false);

        // The screen runs the display's slide once, hidden, as soon as motion is allowed; the presses come after it.
        long warming = clock.GetTimestamp();
        string warm = await WaitForWarmAsync(session, clock, stop).ConfigureAwait(false);
        stage(string.Create(CultureInfo.InvariantCulture, $"warm-up {warm} after {clock.GetElapsedTime(warming).TotalMilliseconds:F0} ms"));

        // The start state is read once the hidden warm-up is over: while it runs, the display is mid-slide inside its
        // hidden region, so reading earlier sees a display that is not away (run 47226329688 on Linux: "warm":"running").
        JsonNode none = await ReadStateAsync(session).ConfigureAwait(false);
        states.Add(none);
        stage("None: " + none.ToJsonString());

        // Chromium's own trace of both moves, summarized into the log after the run: where its threads spent the time between
        // frames, and how many of the frames the host asked for reached each step of Chromium's frame pipeline, up to the
        // capture that hands a frame to the host. A run that ends before the trace arrives keeps the three states.
        return await TraceSummary.RecordAsync(
            session,
            TraceSummary.Categories,
            async () =>
            {
                states.Add(await PressAndFollowAsync(session, none["button"]!, clock, stage, "Golden Right", stop).ConfigureAwait(false));
                states.Add(await PressAndFollowAsync(session, states[1]["button"]!, clock, stage, "None again", stop).ConfigureAwait(false));
            },
            stage,
            clock,
            Step).ConfigureAwait(false);
    }

    /// <summary>Presses Diagnostics while sampling the move on every frame, waits for it to settle and reads the state.</summary>
    /// <returns>The settled state, with the move's samples as its <c>motion</c>, and the press's name and when it was sent on the
    /// run's clock as its <c>press</c> and <c>pressedAt</c>.</returns>
    private static async Task<JsonNode> PressAndFollowAsync(DevToolsSession session, JsonNode button, TimeProvider clock, Action<string> stage, string name, CancellationToken stop)
    {
        _ = await session.EvaluateAsync(MotionStartScript, Step).ConfigureAwait(false);
        long pressed = clock.GetTimestamp();
        await ClickAsync(session, button, stage, "Diagnostics").ConfigureAwait(false);
        await Task.Delay(Settle, clock, stop).ConfigureAwait(false);
        JsonNode motion = JsonNode.Parse(await session.EvaluateAsync(MotionStopScript, Step).ConfigureAwait(false)) ?? new JsonArray();
        JsonNode state = await ReadStateAsync(session).ConfigureAwait(false);
        stage(name + ": " + state.ToJsonString());
        stage(name + " move (ms, orb left, display left) on each frame: " + motion.ToJsonString());
        state["motion"] = motion;
        state["press"] = name;
        state["pressedAt"] = pressed;
        return state;
    }

    /// <summary>Waits until the screen's hidden warm-up slide is done, or for <see cref="Step"/>.</summary>
    /// <returns>The warm-up's last state.</returns>
    private static async Task<string> WaitForWarmAsync(DevToolsSession session, TimeProvider clock, CancellationToken stop)
    {
        long start = clock.GetTimestamp();
        while (true)
        {
            string warm = (string?)(await ReadStateAsync(session).ConfigureAwait(false))["warm"] ?? "missing";
            if (string.Equals(warm, "done", StringComparison.Ordinal) || clock.GetElapsedTime(start) > Step)
            {
                return warm;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), clock, stop).ConfigureAwait(false);
        }
    }

    private static async Task<JsonNode> ReadStateAsync(DevToolsSession session) =>
        JsonNode.Parse(await session.EvaluateAsync(StateScript, Step).ConfigureAwait(false))
            ?? throw new InvalidOperationException("The screen's elements are gone.");

    /// <summary>Presses and releases the left button at a page point, as Chromium's input pipeline receives a mouse click.</summary>
    private static async Task ClickAsync(DevToolsSession session, JsonNode point, Action<string> stage, string what)
    {
        double x = (double)point["x"]!;
        double y = (double)point["y"]!;
        stage(string.Create(CultureInfo.InvariantCulture, $"press {what} at {x:F0},{y:F0}"));
        foreach (string type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            var parameters = new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = "left", ["clickCount"] = string.Equals(type, "mouseMoved", StringComparison.Ordinal) ? 0 : 1 };
            _ = await session.SendAsync("Input.dispatchMouseEvent", parameters, Step).ConfigureAwait(false);
        }
    }

    private static bool IsApplicationPage(JsonNode target) =>
        string.Equals((string?)target["type"], "page", StringComparison.Ordinal)
        && ((string?)target["url"] ?? string.Empty).StartsWith("http://127.0.0.1", StringComparison.Ordinal);

    /// <summary>When a column jumped, in ms from its move's start: its last frame at its first value, and its first at its last.</summary>
    private sealed record JumpTimes(double From, double To);
}
