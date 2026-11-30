// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Drives the shared case table of the Windows and Linux browser-audio redirection proofs on the thread that owns CEF:
/// it serves <see cref="AudioProofPage"/> on two loopback sites, runs every case through the DevTools protocol while
/// pumping the browser, closes the browser right after the final ramp and finds every ramp in the mixer's drained
/// output. The OS fixture owns the mixer, its output and the redirection; this driver only uses the browser contract.
/// The Linux page speech proof runs its own steps on DENICE's application page with <see cref="Drive"/>.
/// </summary>
internal static class AudioProofDriver
{
    private static readonly TimeSpan CaseLimit = TimeSpan.FromSeconds(60);

    /// <summary>Runs every case and returns the evidence.</summary>
    /// <param name="services">The real system services.</param>
    /// <param name="browser">The browser created with the proof's mixer.</param>
    /// <param name="core">The started mixer core.</param>
    /// <param name="cache">The browser cache directory.</param>
    /// <param name="explicitDevice">The label of the output device the explicit-device case selects.</param>
    /// <param name="stage">Writes a progress marker.</param>
    /// <param name="started">Runs once the page has loaded, before the first case (the OS fixture adds always-on sources here,
    /// once the browser drains the mixer).</param>
    /// <param name="only">The page cases to run instead of the whole table (the Windows media-element reference pass runs
    /// only "concurrent"), or null for the whole table.</param>
    /// <returns>The evidence.</returns>
    internal static Evidence Run(ISystemServices services, IPlatformBrowser browser, MixerCore core, string cache, string explicitDevice, Action<string> stage, Action? started = null, IReadOnlyList<string>? only = null)
    {
        using LoopbackPageServer server = LoopbackPageServer.Start(AudioProofPage.Html);
        return Drive(services, browser, core, cache, server.First, stage, started, driving =>
        {
            if (only is null)
            {
                RunCases(driving, server, explicitDevice);
            }
            else
            {
                foreach (string call in only)
                {
                    driving.Case(call);
                }
            }
        });
    }

    /// <summary>
    /// Starts the browser on a page, attaches to it once it has loaded, measures the page clock, runs the steps while
    /// pumping the browser, then closes and shuts the browser down with the mixer running and returns the evidence.
    /// </summary>
    /// <param name="services">The real system services.</param>
    /// <param name="browser">The browser created with the proof's mixer.</param>
    /// <param name="core">The started mixer core.</param>
    /// <param name="cache">The browser cache directory.</param>
    /// <param name="start">The page the browser starts on.</param>
    /// <param name="stage">Writes a progress marker.</param>
    /// <param name="started">Runs once the page has loaded, before the DevTools session attaches, or null.</param>
    /// <param name="steps">The run's steps, on the thread that owns CEF.</param>
    /// <returns>The evidence.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The attached session is disposed by the using declaration once the awaited task completes.")]
    internal static Evidence Drive(ISystemServices services, IPlatformBrowser browser, MixerCore core, string cache, Uri start, Action<string> stage, Action? started, Action<Driving> steps)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(steps);
        TimeProvider clock = services.Clock;
        var evidence = new Evidence();
        evidence.Log.SpeechProgress = () => core.SpeechFramesMixed;
        long origin = clock.GetTimestamp();
        evidence.Log.Now = () => clock.GetElapsedTime(origin).TotalMilliseconds;
        int port = FreePort();
        stage("starting the browser at " + start);
        browser.Start(start, 400, 200, CountingFrames.Create(), LoggingSink.Create(evidence.Log), cache, port);
        stage($"browser started, DevTools port {port}");
        var driving = new Driving(browser, clock, evidence, stage, port);
        try
        {
            driving.PumpUntil(TimeSpan.FromSeconds(30), () => browser.IsReady);
            evidence.Results["ready"] = browser.IsReady ? "true" : "false";
            started?.Invoke();
            using DevToolsSession session = driving.Await(DevToolsSession.AttachAsync(port, clock));
            driving.Session = session;
            driving.MeasurePageClock();
            steps(driving);
        }
        finally
        {
            // Right after the final ramp: close and shut down with the mixer running.
            evidence.Log.PacketsAtCloseRequest = evidence.Log.Packets.Count;
            evidence.Log.Mark($"cases done; close requested ({evidence.Log.Packets.Count} packets so far)");
            browser.RequestClose();
            driving.PumpUntil(TimeSpan.FromSeconds(15), () => browser.IsClosed);
            evidence.Log.Mark($"browser closed ({evidence.Log.Packets.Count} packets so far)");
            evidence.Results["closed"] = browser.IsClosed ? "true" : "false";
            browser.Shutdown();
            evidence.Log.Mark($"CEF shut down ({evidence.Log.Packets.Count} packets so far)");
            stage("CEF shut down");
        }

        evidence.Left = [.. evidence.Log.Packets.SelectMany(packet => packet)];
        evidence.Right = [.. evidence.Log.RightPackets.SelectMany(packet => packet)];
        return evidence;
    }

    private static void RunCases(Driving driving, LoopbackPageServer server, string explicitDevice)
    {
        string[] first = ["midi", "cold", "silenceSame", "silenceNew", "concurrent", "devices", $"explicit({JsonValue.Create(explicitDevice).ToJsonString()})", "speech"];
        foreach (string call in first)
        {
            driving.Case(call);
        }

        driving.Await(driving.Session.NavigateAsync(server.Second, CaseLimit));
        driving.Stage("navigated cross-site to " + server.Second);
        driving.Case("navCold");
        driving.Case("final");
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        probe.Dispose();
        return port;
    }

    /// <summary>What one proof run produced.</summary>
    internal sealed class Evidence
    {
        /// <summary>Gets the mixed audio the sink received.</summary>
        internal SinkLog Log { get; } = new();

        /// <summary>Gets each case's JSON result.</summary>
        internal SortedDictionary<string, string> Results { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets or sets the mixed left channel.</summary>
        internal float[] Left { get; set; } = [];

        /// <summary>Gets or sets the mixed right channel.</summary>
        internal float[] Right { get; set; } = [];

        /// <summary>Gets or sets host milliseconds minus page milliseconds (performance.now).</summary>
        internal double PageOffsetMilliseconds { get; set; }

        /// <summary>Gets or sets half the round trip of the clock measurement.</summary>
        internal double PageOffsetUncertaintyMilliseconds { get; set; }

        /// <summary>Gets or sets the software paints CEF reported.</summary>
        internal int CpuPaints { get; set; }
    }

    /// <summary>The steps' view of a run: the attached page session, pumping the browser while awaiting, and the evidence.</summary>
    internal sealed class Driving
    {
        private readonly IPlatformBrowser _browser;
        private DevToolsSession? _session;

        internal Driving(IPlatformBrowser browser, TimeProvider clock, Evidence evidence, Action<string> stage, int port)
        {
            _browser = browser;
            Clock = clock;
            Evidence = evidence;
            Stage = stage;
            Port = port;
        }

        /// <summary>Gets the injected clock.</summary>
        internal TimeProvider Clock { get; }

        /// <summary>Gets the evidence being gathered.</summary>
        internal Evidence Evidence { get; }

        /// <summary>Gets the progress marker writer.</summary>
        internal Action<string> Stage { get; }

        /// <summary>Gets the browser's remote-debugging port.</summary>
        internal int Port { get; }

        /// <summary>Gets or sets the DevTools session attached to the page.</summary>
        internal DevToolsSession Session
        {
            get => _session ?? throw new InvalidOperationException("No DevTools session is attached yet.");
            set => _session = value;
        }

        /// <summary>Evaluates one case function of the page and records its JSON result under the case's name.</summary>
        /// <param name="call">The call, with or without arguments.</param>
        internal void Case(string call) => Evaluate(call.Split('(')[0], call.Contains('(', StringComparison.Ordinal) ? $"cases.{call}" : $"cases.{call}()");

        /// <summary>Evaluates an expression in the page and records its JSON result under a name.</summary>
        /// <param name="name">The result's name.</param>
        /// <param name="expression">The expression, awaited when it is a promise.</param>
        /// <returns>The JSON result.</returns>
        internal string Evaluate(string name, string expression)
        {
            long started = Clock.GetTimestamp();
            string result = Await(Session.EvaluateAsync(expression, CaseLimit));
            Evidence.Results[name] = result;
            Stage(string.Create(CultureInfo.InvariantCulture, $"case {name} ({Clock.GetElapsedTime(started).TotalSeconds:F1} s): {(result.Length > 600 ? result[..600] + "…" : result)}"));
            return result;
        }

        /// <summary>Measures the page's performance.now() against the host clock the mixer stamps packets with.</summary>
        internal void MeasurePageClock()
        {
            // To the evaluation's round trip; a navigation starts a new page clock, so it is measured again after one.
            double before = HostClock.Milliseconds(Clock);
            string page = Await(Session.EvaluateAsync("performance.now() - 0", CaseLimit));
            double after = HostClock.Milliseconds(Clock);
            Evidence.PageOffsetMilliseconds = ((before + after) / 2) - double.Parse(page, CultureInfo.InvariantCulture);
            Evidence.PageOffsetUncertaintyMilliseconds = (after - before) / 2;
        }

        /// <summary>Pumps the browser until a task completes, at most the case limit and five seconds.</summary>
        /// <typeparam name="T">The result type.</typeparam>
        /// <param name="task">The task.</param>
        /// <returns>Its result.</returns>
        internal T Await<T>(Task<T> task)
        {
            PumpUntil(CaseLimit + TimeSpan.FromSeconds(5), () => task.IsCompleted);
            return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("A proof case did not complete.");
        }

        /// <summary>Pumps the browser until a task completes, at most the case limit and five seconds.</summary>
        /// <param name="task">The task.</param>
        internal void Await(Task task)
        {
            PumpUntil(CaseLimit + TimeSpan.FromSeconds(5), () => task.IsCompleted);
            if (!task.IsCompleted)
            {
                throw new TimeoutException("A proof step did not complete.");
            }

            task.GetAwaiter().GetResult();
        }

        /// <summary>Pumps the browser until a condition holds or the limit passes.</summary>
        /// <param name="limit">The limit.</param>
        /// <param name="done">The condition.</param>
        internal void PumpUntil(TimeSpan limit, Func<bool> done)
        {
            long start = Clock.GetTimestamp();
            while (!done() && Clock.GetElapsedTime(start) < limit)
            {
                try
                {
                    _browser.Pump();
                }
                catch (InvalidOperationException error) when (error.Message.Contains("CPU pixels", StringComparison.Ordinal))
                {
                    // No GPU in the proof host: CEF paints in software. Frames are not needed for the audio proof.
                    Evidence.CpuPaints++;
                }

                Task.Delay(TimeSpan.FromMilliseconds(2), Clock).GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>Counts nothing and draws nothing: the audio proof needs no frames.</summary>
    private sealed class CountingFrames : IPlatformBrowserFrameSink
    {
        private CountingFrames()
        {
        }

        public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
        {
        }

        public void OnPopup(bool visible, int x, int y, int width, int height)
        {
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Contract fakes are created behind their interface (DN0003, DN0006).")]
        internal static IPlatformBrowserFrameSink Create() => new CountingFrames();
    }
}
