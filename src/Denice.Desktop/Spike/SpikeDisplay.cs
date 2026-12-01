// Copyright (c) Denice.ai. All rights reserved.

// SPIKE (throwaway): the browser display over Denice's GPU scene. Not production code; no tests; macOS only.
#pragma warning disable

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.Desktop.Spike;

/// <summary>
/// Tim's design: two browser instances only. Instance 1 is Denice's main browser, whose page holds the display's chrome
/// (display.js). Instance 2 is the embedded browser: its tabs are CEF browsers, created hidden and swapped in, and only
/// the one active tab is shown in the one display, drawn by the host inside the display's view. Hidden tabs are
/// <c>WasHidden(true)</c> and do not paint.
/// <para>
/// OPEN DECISION (not decided here): a real second instance needs its own <c>CefRequestContext</c>, which crashes in
/// <c>--single-process</c>. So the embedded tabs share the main browser's (global) request context: a real second instance
/// needs multi-process CEF (and redoing audio capture) or the embedded tabs share the main profile.
/// </para>
/// Enabled only when DENICE_SPIKE_DIR names the spike's folder (a spike switch; it would never ship).
/// </summary>
internal sealed class SpikeDisplay
{
    private const string AppHost = "app.denice.test";
    private const double SlideMs = 350;
    private const double FrameWaitMs = 1500;
    private const double SwapWaitMs = 500;
    private static readonly CubicBezier TransformEase = new(.2, .8, .2, 1);
    private static readonly CubicBezier OpacityEase = new(.25, .1, .25, 1); // CSS "ease": the mock-up's opacity timing
    private readonly Dictionary<int, Tab> _tabs = [];
    private readonly StreamWriter _log;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly List<(long Due, Action Run)> _queue = [];
    private IChromiumHost? _host;
    private ISpikeWindow? _window;
    private Geometry? _geo;
    private Geometry? _shown;
    private long _geoAt;
    private int _active;
    private int _nextId = 1;
    private Transition? _transition;
    private bool _keysToTab;
    private bool _mouseInTab;

    private SpikeDisplay(string dir, bool demo)
    {
        Dir = dir;
        Demo = demo;
        Directory.CreateDirectory(Path.Combine(dir, "out"));
        _log = new StreamWriter(Path.Combine(dir, "out", "host.log"), append: false) { AutoFlush = true };
        Log($"spike start dir={dir} demo={demo} pid={Environment.ProcessId}");
    }

    /// <summary>Gets the spike, or null when the run is not a spike run.</summary>
    internal static SpikeDisplay? Current { get; } = FromEnvironment();

    internal string Dir { get; }

    internal bool Demo { get; }

    internal Uri MainUrl => new($"http://{AppHost}/main.html?demo={Environment.GetEnvironmentVariable("DENICE_SPIKE_DEMO")}");

    internal string CacheRoot => Path.Combine(Dir, "cef-profile");

    internal DesktopFrames? Frames { get; set; }

    internal CefBrowser? Main { get; set; }

    internal bool Finished { get; private set; }

    internal bool HasOpenTabs => _tabs.Values.Any(t => !t.Closed);

    private static SpikeDisplay? FromEnvironment()
    {
        string? dir = Environment.GetEnvironmentVariable("DENICE_SPIKE_DIR");
        return string.IsNullOrEmpty(dir) ? null : new SpikeDisplay(dir, Environment.GetEnvironmentVariable("DENICE_SPIKE_DEMO") == "1");
    }

    internal void Log(string text)
    {
        double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        lock (_log)
        {
            _log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{ms,10:F1} {DateTime.Now:h:mm:ss.fff tt} {text}"));
        }
    }

    internal void Attach(IChromiumHost host) => _host = host;

    private int _mainFrames;

    /// <summary>A main-page frame arrived (instance 1).</summary>
    internal void OnMainFrame()
    {
        _mainFrames++;

        // The display's chrome on screen is this frame's; the tab and the frost follow the geometry this frame was painted
        // with, so they move with the chrome even when the page's frames come late (a stall starved them by ~0.5 s).
        _shown = _geo;
        if (Environment.GetEnvironmentVariable("DENICE_SPIKE_TRACE") == "1")
        {
            Log($"main frame {_mainFrames}");
        }
    }

    internal void AttachWindow(ISpikeWindow window) => _window = window;

    /// <summary>Serves the main page (instance 1) and the mock-up's sample sites (for the tabs of instance 2).</summary>
    internal void RegisterSchemes()
    {
        var pages = new Pages(this);
        CefRuntime.RegisterSchemeHandlerFactory("http", AppHost, pages);
        CefRuntime.RegisterSchemeHandlerFactory("https", "denice.ai", pages);
        CefRuntime.RegisterSchemeHandlerFactory("http", "example.test", pages);
        Log("scheme handlers registered: http://app.denice.test (main page), https://denice.ai and http://example.test (sample sites)");
    }

    /// <summary>Wraps the main browser so the window's input reaches the active tab inside the display's view.</summary>
    internal IPlatformBrowser Route(IPlatformBrowser main) => new InputRouter(this, main);

    /// <summary>Main loop tick: runs queued injected input whose time has come.</summary>
    internal void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Due <= now)
            {
                Action run = _queue[i].Run;
                _queue.RemoveAt(i--);
                run();
            }
        }
    }

    internal void CloseAll()
    {
        foreach (Tab tab in _tabs.Values)
        {
            tab.Browser?.GetHost().CloseBrowser(true);
        }
    }

    /// <summary>A console message from the main page: "DISPLAY {json}" is a command from the display's chrome or the demo.</summary>
    internal bool OnMainConsole(string message)
    {
        if (!message.StartsWith("DISPLAY ", StringComparison.Ordinal))
        {
            Log("main console: " + message);
            return false;
        }

        try
        {
            Command(JsonNode.Parse(message[8..])!.AsObject());
        }
        catch (Exception error)
        {
            Log("command failed: " + error);
        }

        return true;
    }

    /// <summary>What the window draws for the display this frame; called under the frames lock, on the main thread.</summary>
    internal DisplayDraw? Compose()
    {
        // A report no page frame followed (the page had nothing new to paint) is taken once it is 100 ms old.
        if (_shown != _geo && Stopwatch.GetElapsedTime(_geoAt).TotalMilliseconds > 100)
        {
            _shown = _geo;
        }

        if (_shown is not { } geo || geo.Opacity <= 0.001f)
        {
            return null;
        }

        var layers = new List<LayerDraw>(2);
        long now = Stopwatch.GetTimestamp();
        if (_transition is { } tr && tr.Started is null && Stopwatch.GetElapsedTime(tr.Requested).TotalMilliseconds > (tr.Swap ? SwapWaitMs : FrameWaitMs))
        {
            Begin(tr, "waited");
        }

        if (_transition is { Started: null })
        {
            layers.Add(new LayerDraw(LayerDraw.Frozen, 0, 1));
        }
        else if (_transition is { Started: long started } t)
        {
            double p = Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds / SlideMs, 0, 1);
            if (p >= 1)
            {
                Log($"transition {t.Kind} done");
                _transition = null;
                layers.Add(new LayerDraw(_active, 0, 1));
            }
            else
            {
                float e = (float)TransformEase.Solve(p);
                float o = (float)OpacityEase.Solve(p);
                float dir = t.Kind switch { Slide.Right => 1, Slide.Left => -1, _ => 0 };
                layers.Add(new LayerDraw(LayerDraw.Frozen, -40 * dir * e, 1 - o));
                layers.Add(new LayerDraw(_active, 40 * dir * (1 - e), o));
            }
        }
        else if (_active != 0)
        {
            layers.Add(new LayerDraw(_active, 0, 1));
        }

        return new DisplayDraw(geo.Browser, geo.Radius, geo.Border, geo.Opacity, geo.View, geo.Prog, layers);
    }

    private void Command(JsonObject c)
    {
        string cmd = (string)c["cmd"]!;
        if (cmd != "geo")
        {
            Log("cmd " + c.ToJsonString());
        }

        switch (cmd)
        {
            case "geo":
                OnGeometry(c);
                break;
            case "ready":
                break;
            case "back":
                Navigate(Slide.Left, t => t.Browser!.GoBack());
                break;
            case "forward":
                Navigate(Slide.Right, t => t.Browser!.GoForward());
                break;
            case "reload":
                Navigate(Slide.Fade, t => t.Browser!.Reload());
                break;
            case "navigate":
                string url = (string)c["url"]!;
                Navigate(Slide.Right, t => t.Browser!.GetMainFrame().LoadUrl(url));
                break;
            case "create":
                Create((string)c["url"]!, hidden: true);
                break;
            case "swap":
                Swap((int)c["tab"]!);
                break;
            case "scheme":
                _window?.SetAppearance((string)c["mode"]!);
                Log("app appearance set to " + (string)c["mode"]!);
                break;
            case "click":
                InjectClick((double)c["x"]!, (double)c["y"]!);
                break;
            case "clickTab":
                LocateInTab((string)c["selector"]!);
                break;
            case "type":
                InjectText((string)c["text"]!, c["enter"] is { } enter && (bool)enter);
                break;
            case "stats":
                EmitStats();
                break;
            case "log":
                Log("page: " + (string)c["text"]!);
                break;
            case "done":
                EmitStats();
                Finished = true;
                break;
        }
    }

    private void OnGeometry(JsonObject c)
    {
        static SKRect R(JsonNode? n) => SKRect.Create((float)(double)n![0]!, (float)(double)n[1]!, (float)(double)n[2]!, (float)(double)n[3]!);
        var geo = new Geometry(R(c["view"]), R(c["browser"]), (float)(double)c["radius"]!, (float)(double)c["border"]!, R(c["prog"]), (float)(double)c["opacity"]!, (bool)c["away"]!, (bool)c["dark"]!);
        Geometry? before = _geo;
        _geo = geo;
        _geoAt = Stopwatch.GetTimestamp();
        if (before is null || before.Value.Away != geo.Away || before.Value.Dark != geo.Dark || Environment.GetEnvironmentVariable("DENICE_SPIKE_TRACE") == "1")
        {
            Log($"geometry view={geo.View} away={geo.Away} opacity={geo.Opacity:F2} mainPageDark={geo.Dark}");
        }

        if (_tabs.Count == 0)
        {
            // Starting state: the display opens with one tab.
            Create("https://denice.ai/", hidden: false);
        }
        else if (_tabs.TryGetValue(_active, out Tab? active))
        {
            Resize(active);
        }
    }

    private void Create(string url, bool hidden)
    {
        var tab = new Tab(this, _nextId++) { Hidden = hidden, Url = url };
        SizeToView(tab);
        _tabs[tab.Id] = tab;
        if (!hidden)
        {
            _active = tab.Id;
        }

        var window = CefWindowInfo.Create();
        window.SetAsWindowless(nint.Zero, true);
        window.SharedTextureEnabled = true;
        window.RuntimeStyle = CefRuntimeStyle.Alloy;
        var settings = new CefBrowserSettings { WindowlessFrameRate = 60, BackgroundColor = new CefColor(0, 0, 0, 0) };

        // The shared (global) request context: the OPEN DECISION above.
        CefBrowserHost.CreateBrowser(window, tab.Client, settings, url, null, CefRequestContext.GetGlobalContext());
        Log($"tab {tab.Id} create requested {(hidden ? "HIDDEN" : "active")} {tab.Width}x{tab.Height} {url} (shared global request context)");
        Emit(new JsonObject { ["type"] = "created", ["tab"] = tab.Id, ["hidden"] = hidden });
        Publish();
    }

    private void SizeToView(Tab tab)
    {
        SKRect view = _geo?.View ?? SKRect.Create(800, 520);
        tab.Width = Math.Max(1, (int)Math.Round(view.Width));
        tab.Height = Math.Max(1, (int)Math.Round(view.Height));
    }

    private void Resize(Tab tab)
    {
        int w = tab.Width, h = tab.Height;
        SizeToView(tab);
        if (w != tab.Width || h != tab.Height)
        {
            tab.Browser?.GetHost().WasResized();
        }
    }

    private void Navigate(Slide hint, Action<Tab> go)
    {
        if (!_tabs.TryGetValue(_active, out Tab? tab) || tab.Browser is null)
        {
            return;
        }

        BeginNavigation(tab, hint);
        go(tab);
    }

    /// <summary>Freezes the page now shown, so it can leave while the next one arrives (navigation and reload).</summary>
    private void BeginNavigation(Tab tab, Slide hint)
    {
        if (_transition is { Started: null })
        {
            return;
        }

        Frames?.FreezeTab(tab.Id);
        _transition = new Transition { Hint = hint, FromIndex = CurrentIndex(tab), Requested = Stopwatch.GetTimestamp() };
        Log($"tab {tab.Id} navigation begins (hint {hint}, history index {_transition.FromIndex})");
    }

    private void Swap(int id)
    {
        if (id == _active || !_tabs.TryGetValue(id, out Tab? next))
        {
            return;
        }

        if (_tabs.TryGetValue(_active, out Tab? old))
        {
            Frames?.FreezeTab(old.Id);
            old.Hidden = true;
            old.Browser?.GetHost().WasHidden(true);
            Log($"tab {old.Id} hidden (WasHidden true)");
        }

        _active = id;
        _transition = new Transition { Kind = Slide.Fade, Swap = true, LoadDone = true, Requested = Stopwatch.GetTimestamp() };
        next.Hidden = false;
        next.FramesSinceShown = 0;
        CefBrowserHost? host = next.Browser?.GetHost();
        host?.WasHidden(false);
        Resize(next);
        host?.Invalidate(CefPaintElementType.View);
        Log($"tab {id} swapped into the display (WasHidden false)");
        Publish();
    }

    private void Begin(Transition t, string why)
    {
        t.Kind ??= t.Hint;
        t.Started = Stopwatch.GetTimestamp();
        Log(string.Create(CultureInfo.InvariantCulture, $"transition {t.Kind} starts ({why}) {Stopwatch.GetElapsedTime(t.Requested).TotalMilliseconds:F0} ms after the request"));
    }

    private static int CurrentIndex(Tab tab)
    {
        int index = -1;
        tab.Browser?.GetHost().GetNavigationEntries(new IndexVisitor(i => index = i), false);
        return index;
    }

    private void OnLoadingState(Tab tab, bool loading, bool back, bool forward)
    {
        tab.Loading = loading;
        tab.CanGoBack = back;
        tab.CanGoForward = forward;
        if (tab.Id == _active)
        {
            if (loading)
            {
                tab.Progress = 0;
                BeginNavigation(tab, Slide.Right);
                tab.FramesSinceCommit = 0;
            }
            else if (_transition is { Started: null, Swap: false } t)
            {
                int to = CurrentIndex(tab);
                t.Kind = t.Hint == Slide.Fade ? Slide.Fade : to > t.FromIndex ? Slide.Right : to < t.FromIndex ? Slide.Left : Slide.Fade;
                t.LoadDone = true;
                Log($"tab {tab.Id} loaded {tab.Url} (history index {t.FromIndex} -> {to}: {t.Kind})");
                if (tab.FramesSinceCommit > 0)
                {
                    Begin(t, "page painted");
                }
            }
        }

        Publish();
    }

    private void OnTabFrame(Tab tab)
    {
        tab.Frames++;
        tab.FramesSinceCommit++;
        tab.FramesSinceShown++;
        if (tab.Hidden)
        {
            tab.FramesWhileHidden++;
        }

        if (tab.Id == _active && _transition is { Started: null, LoadDone: true } t)
        {
            Begin(t, t.Swap ? "swapped tab painted" : "page painted");
        }
    }

    private void Publish()
    {
        if (!_tabs.TryGetValue(_active, out Tab? tab))
        {
            return;
        }

        Emit(new JsonObject
        {
            ["type"] = "state",
            ["tab"] = tab.Id,
            ["url"] = tab.Url,
            ["title"] = tab.Title,
            ["loading"] = tab.Loading,
            ["progress"] = tab.Progress,
            ["canGoBack"] = tab.CanGoBack,
            ["canGoForward"] = tab.CanGoForward,
            ["tabs"] = Tabs(),
        });
    }

    private JsonArray Tabs()
    {
        var all = new JsonArray();
        foreach (Tab t in _tabs.Values)
        {
            all.Add(new JsonObject { ["id"] = t.Id, ["title"] = t.Title, ["active"] = t.Id == _active, ["frames"] = t.Frames, ["framesWhileHidden"] = t.FramesWhileHidden });
        }

        return all;
    }

    private void EmitStats()
    {
        JsonArray tabs = Tabs();
        Log("stats " + tabs.ToJsonString());
        Emit(new JsonObject { ["type"] = "stats", ["tabs"] = tabs });
    }

    private void Emit(JsonObject evt)
    {
        if (Main is { } main)
        {
            main.GetMainFrame().ExecuteJavaScript($"window.deniceDisplayEvent && window.deniceDisplayEvent({evt.ToJsonString()});", string.Empty, 0);
        }
    }

    private void InjectClick(double x, double y)
    {
        if (_window is not { } window)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        long ms = Stopwatch.Frequency / 1000;
        window.PostMouse(x, y, MouseKind.Move);
        _queue.Add((now + (60 * ms), () => window.PostMouse(x, y, MouseKind.Down)));
        _queue.Add((now + (150 * ms), () => window.PostMouse(x, y, MouseKind.Up)));
        Log(string.Create(CultureInfo.InvariantCulture, $"posted mouse move, down and up NSEvents into the app's own Cocoa queue at scene {x:F0},{y:F0}"));
    }

    private void InjectText(string text, bool enter)
    {
        if (_window is not { } window)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        long step = Stopwatch.Frequency * 70 / 1000;
        int i = 0;
        foreach (char ch in text)
        {
            char key = ch;
            _queue.Add((now + (step * ++i), () => window.PostKey(key)));
        }

        if (enter)
        {
            _queue.Add((now + (step * (i + 4)), () => window.PostKey('\r')));
        }

        Log($"posting key NSEvents into the app's own Cocoa queue: '{text}'{(enter ? " + Return" : string.Empty)}");
    }

    private void LocateInTab(string selector)
    {
        if (_tabs.TryGetValue(_active, out Tab? tab) && tab.Browser is { } browser)
        {
            string js = $"(() => {{ const e = document.querySelector({JsonSerializer.Serialize(selector)}); if (!e) return; const r = e.getBoundingClientRect(); console.log('RECT ' + JSON.stringify({{ x: r.left + Math.min(r.width / 2, 40), y: r.top + r.height / 2 }})); }})();";
            browser.GetMainFrame().ExecuteJavaScript(js, string.Empty, 0);
        }
    }

    private void OnTabConsole(Tab tab, string message)
    {
        if (message.StartsWith("RECT ", StringComparison.Ordinal) && _geo is { } geo)
        {
            JsonObject r = JsonNode.Parse(message[5..])!.AsObject();
            InjectClick(geo.View.Left + (double)r["x"]!, geo.View.Top + (double)r["y"]!);
        }
        else
        {
            Log($"tab {tab.Id} console: {message}");
        }
    }

    // ---------------------------------------------------------------- input

    private (CefBrowserHost Host, int X, int Y)? Hit(int x, int y, bool captured)
    {
        if (_geo is { } geo && !geo.Away && geo.Opacity > 0.5f && (captured || geo.View.Contains(x, y))
            && _tabs.TryGetValue(_active, out Tab? tab) && tab.Browser is { } browser)
        {
            return (browser.GetHost(), x - (int)geo.View.Left, y - (int)geo.View.Top);
        }

        return null;
    }

    /// <summary>A key from the window: to the active tab when it was last clicked, otherwise to the main page.</summary>
    internal void Key(bool down, int nativeKeyCode, string characters, string unmodified, int modifiers)
    {
        CefBrowserHost? host = _keysToTab && _tabs.TryGetValue(_active, out Tab? tab) ? tab.Browser?.GetHost() : Main?.GetHost();
        if (host is null)
        {
            return;
        }

        char ch = characters.Length > 0 ? characters[0] : '\0';
        char un = unmodified.Length > 0 ? unmodified[0] : ch;
        var flags = CefEventFlags.None;
        if ((modifiers & (1 << 17)) != 0)
        {
            flags |= CefEventFlags.ShiftDown;
        }

        var evt = new CefKeyEvent
        {
            EventType = down ? CefKeyEventType.RawKeyDown : CefKeyEventType.KeyUp,
            WindowsKeyCode = KeyCodes.Windows(nativeKeyCode, un),
            NativeKeyCode = nativeKeyCode,
            Character = ch,
            UnmodifiedCharacter = un,
            Modifiers = flags,
        };
        host.SendKeyEvent(evt);
        if (down && (ch == '\r' || (ch >= 0x20 && ch != 0x7f && ch < 0xF700)))
        {
            evt.EventType = CefKeyEventType.Char;
            host.SendKeyEvent(evt);
        }
    }

    private sealed class InputRouter(SpikeDisplay spike, IPlatformBrowser main) : IPlatformBrowser
    {
        public bool IsClosed => main.IsClosed;

        public bool IsReady => main.IsReady;

        public string? LastLoadError => main.LastLoadError;

        public void Start(Uri url, int width, int height, IPlatformBrowserFrameSink frames, IPlatformBrowserAudioSink audio, string cachePath, int debugPort) => throw new NotSupportedException();

        public void Pump() => main.Pump();

        public void Navigate(Uri url) => main.Navigate(url);

        public void Resize(int width, int height) => main.Resize(width, height);

        public void RequestClose() => main.RequestClose();

        public void Shutdown() => main.Shutdown();

        public void MouseMove(int x, int y, bool leave)
        {
            if (spike.Hit(x, y, spike._mouseInTab) is { } hit)
            {
                hit.Host.SendMouseMoveEvent(new CefMouseEvent(hit.X, hit.Y, CefEventFlags.None), leave);
            }
            else
            {
                main.MouseMove(x, y, leave);
            }
        }

        public void MouseClick(int x, int y, int button, bool mouseUp, int clickCount)
        {
            var hit = spike.Hit(x, y, mouseUp && spike._mouseInTab);
            if (!mouseUp)
            {
                // Focus follows the click: keys go to the tab or to the display's chrome.
                spike._mouseInTab = hit is not null;
                spike._keysToTab = hit is not null;
                spike.Main?.GetHost().SetFocus(hit is null);
                hit?.Host.SetFocus(true);
            }

            spike.Log($"mouse {(mouseUp ? "up" : "down")} at scene {x},{y} -> {(hit is { } h ? $"tab {spike._active} at {h.X},{h.Y}" : "main page")}");
            if (hit is { } target)
            {
                target.Host.SendMouseClickEvent(new CefMouseEvent(target.X, target.Y, CefEventFlags.None), (CefMouseButtonType)button, mouseUp, clickCount);
            }
            else
            {
                main.MouseClick(x, y, button, mouseUp, clickCount);
            }

            if (mouseUp)
            {
                spike._mouseInTab = false;
            }
        }

        public void MouseWheel(int x, int y, int deltaX, int deltaY)
        {
            if (spike.Hit(x, y, false) is { } hit)
            {
                hit.Host.SendMouseWheelEvent(new CefMouseEvent(hit.X, hit.Y, CefEventFlags.None), deltaX, deltaY);
            }
            else
            {
                main.MouseWheel(x, y, deltaX, deltaY);
            }
        }
    }

    // ---------------------------------------------------------------- tabs of instance 2

    private enum Slide
    {
        Right,
        Left,
        Fade,
    }

    private readonly record struct Geometry(SKRect View, SKRect Browser, float Radius, float Border, SKRect Prog, float Opacity, bool Away, bool Dark);

    private sealed class Transition
    {
        internal Slide? Kind { get; set; }

        internal Slide Hint { get; init; }

        internal int FromIndex { get; init; }

        internal long Requested { get; init; }

        internal long? Started { get; set; }

        internal bool LoadDone { get; set; }

        internal bool Swap { get; init; }
    }

    private sealed class IndexVisitor(Action<int> current) : CefNavigationEntryVisitor
    {
        protected override bool Visit(CefNavigationEntry entry, bool isCurrent, int index, int total)
        {
            if (isCurrent)
            {
                current(index);
            }

            return true;
        }
    }

    /// <summary>One tab of the embedded instance: a CEF browser with its own client, renderer and GPU layer.</summary>
    private sealed class Tab : IPlatformBrowserFrameSink
    {
        internal Tab(SpikeDisplay owner, int id)
        {
            Owner = owner;
            Id = id;
            Client = new TabClient(this);
        }

        internal SpikeDisplay Owner { get; }

        internal int Id { get; }

        internal TabClient Client { get; }

        internal CefBrowser? Browser { get; set; }

        internal bool Closed { get; set; }

        internal bool Hidden { get; set; }

        internal int Width { get; set; }

        internal int Height { get; set; }

        internal string? Url { get; set; }

        internal string? Title { get; set; }

        internal bool Loading { get; set; }

        internal double Progress { get; set; }

        internal bool CanGoBack { get; set; }

        internal bool CanGoForward { get; set; }

        internal int Frames { get; set; }

        internal int FramesWhileHidden { get; set; }

        internal int FramesSinceCommit { get; set; }

        internal int FramesSinceShown { get; set; }

        public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
        {
            if (popup || Owner.Frames is not { } frames || !DesktopFrames.TryVisible(width, height, visibleX, visibleY, visibleWidth, visibleHeight, out SKRect visible))
            {
                return;
            }

            frames.ImportTab(Id, in buffer, format, width, height, visible);
            Owner.OnTabFrame(this);
        }

        public void OnPopup(bool visible, int x, int y, int width, int height)
        {
        }
    }

    private sealed class TabClient(Tab tab) : CefClient
    {
        private readonly TabRenderer _renderer = new(tab);
        private readonly TabLife _life = new(tab);
        private readonly TabDisplay _display = new(tab);
        private readonly TabLoad _load = new(tab);

        protected override CefRenderHandler GetRenderHandler() => _renderer;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _life;

        protected override CefDisplayHandler GetDisplayHandler() => _display;

        protected override CefLoadHandler GetLoadHandler() => _load;
    }

    private sealed class TabLife(Tab tab) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser)
        {
            tab.Browser = browser;
            if (tab.Hidden)
            {
                browser.GetHost().WasHidden(true);
            }

            tab.Owner.Log($"tab {tab.Id} created (browser id {browser.Identifier}){(tab.Hidden ? ", hidden from creation (WasHidden true)" : string.Empty)}");
        }

        protected override bool OnBeforePopup(CefBrowser browser, CefFrame frame, int popupId, string targetUrl, string targetFrameName, CefWindowOpenDisposition targetDisposition, bool userGesture, CefPopupFeatures popupFeatures, CefWindowInfo windowInfo, ref CefClient client, CefBrowserSettings settings, ref CefDictionaryValue extraInfo, ref bool noJavascriptAccess)
        {
            tab.Owner.Log($"tab {tab.Id} popup blocked: {targetUrl}");
            return true;
        }

        protected override void OnBeforeClose(CefBrowser browser)
        {
            tab.Owner.Log($"tab {tab.Id} closed");
            tab.Browser = null;
            tab.Closed = true;
        }
    }

    private sealed class TabDisplay(Tab tab) : CefDisplayHandler
    {
        protected override void OnAddressChange(CefBrowser browser, CefFrame frame, string url)
        {
            if (frame.IsMain)
            {
                tab.Url = url;
                tab.Owner.Publish();
            }
        }

        protected override void OnTitleChange(CefBrowser browser, string title)
        {
            tab.Title = title;
            tab.Owner.Publish();
        }

        protected override void OnLoadingProgressChange(CefBrowser browser, double progress)
        {
            tab.Progress = progress;
            tab.Owner.Publish();
        }

        protected override bool OnConsoleMessage(CefBrowser browser, CefLogSeverity level, string message, string source, int line)
        {
            tab.Owner.OnTabConsole(tab, message);
            return true;
        }
    }

    private sealed class TabLoad(Tab tab) : CefLoadHandler
    {
        protected override void OnLoadingStateChange(CefBrowser browser, bool isLoading, bool canGoBack, bool canGoForward) =>
            tab.Owner.OnLoadingState(tab, isLoading, canGoBack, canGoForward);

        protected override void OnLoadStart(CefBrowser browser, CefFrame frame, CefTransitionType transitionType)
        {
            if (frame.IsMain)
            {
                tab.FramesSinceCommit = 0;
            }
        }
    }

    private sealed class TabRenderer(Tab tab) : CefRenderHandler
    {
        protected override CefAccessibilityHandler GetAccessibilityHandler() => null!;

        protected override void GetViewRect(CefBrowser browser, out CefRectangle rect) => rect = new CefRectangle(0, 0, tab.Width, tab.Height);

        protected override bool GetScreenInfo(CefBrowser browser, CefScreenInfo screenInfo) => false;

        protected override void OnPopupSize(CefBrowser browser, CefRectangle rect)
        {
        }

        protected override void OnPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, nint buffer, int width, int height) =>
            tab.Owner.Log($"tab {tab.Id} CPU paint (unexpected)");

        protected override void OnAcceleratedPaint(CefBrowser browser, CefPaintElementType type, CefRectangle[] dirtyRects, CefAcceleratedPaintInfo info)
        {
            try
            {
                tab.Owner._host!.ForwardFrame(tab, type, info);
            }
            catch (Exception error)
            {
                tab.Owner.Log($"tab {tab.Id} frame failed: {error.Message}");
            }
        }

        protected override void OnScrollOffsetChanged(CefBrowser browser, double x, double y)
        {
        }

        protected override void OnImeCompositionRangeChanged(CefBrowser browser, CefRange selectedRange, CefRectangle[] characterBounds)
        {
        }
    }

    // ---------------------------------------------------------------- pages

    /// <summary>Serves the main page's files, and renders the mock-up's sample sites from sites.json into page.html.</summary>
    private sealed class Pages(SpikeDisplay spike) : CefSchemeHandlerFactory
    {
        protected override CefResourceHandler Create(CefBrowser browser, CefFrame frame, string schemeName, CefRequest request)
        {
            var uri = new Uri(request.Url);
            string root = Path.Combine(spike.Dir, "pages");
            if (uri.Host == AppHost)
            {
                string path = Path.Combine(root, uri.AbsolutePath.TrimStart('/'));
                return File.Exists(path)
                    ? new Bytes(File.ReadAllBytes(path), Path.GetExtension(path) switch { ".css" => "text/css", ".js" => "text/javascript", _ => "text/html" }, 200)
                    : new Bytes([], "text/plain", 404);
            }

            string key = $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
            JsonObject sites = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "sites", "sites.json")))!.AsObject();
            JsonNode site = sites[key] ?? new JsonObject { ["t"] = "Page not found", ["b"] = $"No sample page at {key}.", ["links"] = new JsonArray("https://denice.ai/") };
            var links = new StringBuilder();
            foreach (JsonNode? link in site["links"]!.AsArray())
            {
                string l = System.Net.WebUtility.HtmlEncode((string)link!);
                links.Append(CultureInfo.InvariantCulture, $"<p><a href=\"{l}\">{l}</a></p>");
            }

            string html = File.ReadAllText(Path.Combine(root, "sites", "page.html"))
                .Replace("{{TITLE}}", System.Net.WebUtility.HtmlEncode((string)site["t"]!), StringComparison.Ordinal)
                .Replace("{{BODY}}", System.Net.WebUtility.HtmlEncode((string)site["b"]!), StringComparison.Ordinal)
                .Replace("{{LINKS}}", links.ToString(), StringComparison.Ordinal);
            spike.Log($"served sample page {key}{(sites[key] is null ? " (not found)" : string.Empty)}");
            return new Bytes(Encoding.UTF8.GetBytes(html), "text/html", sites[key] is null ? 404 : 200);
        }
    }

    private sealed class Bytes(byte[] body, string mime, int status) : CefResourceHandler
    {
        private int _position;

        protected override bool Open(CefRequest request, out bool handleRequest, CefCallback callback)
        {
            handleRequest = true;
            return true;
        }

        protected override void GetResponseHeaders(CefResponse response, out long responseLength, out string redirectUrl)
        {
            response.Status = status;
            response.StatusText = status == 200 ? "OK" : "Not Found";
            response.MimeType = mime;
            response.Charset = "utf-8";
            response.SetHeaderByName("Cache-Control", "no-store", true);
            responseLength = body.Length;
            redirectUrl = null!;
        }

        protected override bool Skip(long bytesToSkip, out long bytesSkipped, CefResourceSkipCallback callback)
        {
            int n = (int)Math.Min(bytesToSkip, body.Length - _position);
            _position += n;
            bytesSkipped = n;
            return n > 0;
        }

        protected override bool Read(Stream response, int bytesToRead, out int bytesRead, CefResourceReadCallback callback)
        {
            int n = Math.Min(bytesToRead, body.Length - _position);
            if (n <= 0)
            {
                bytesRead = 0;
                return false;
            }

            response.Write(body, _position, n);
            _position += n;
            bytesRead = n;
            return true;
        }

        protected override void Cancel()
        {
        }
    }
}

/// <summary>What the OS window does for the spike: injected input into its own event queue, and the app's appearance.</summary>
internal interface ISpikeWindow
{
    /// <summary>Posts a mouse event at a scene point into the app's own Cocoa event queue.</summary>
    void PostMouse(double sceneX, double sceneY, MouseKind kind);

    /// <summary>Posts a key down and up for one character into the app's own Cocoa event queue.</summary>
    void PostKey(char character);

    /// <summary>Sets the app's appearance: "light", "dark", or "system" (follow macOS).</summary>
    void SetAppearance(string mode);
}

internal enum MouseKind
{
    Move,
    Down,
    Up,
}

/// <summary>One layer in the display's view: a tab's layer, or the frozen previous page, offset and faded.</summary>
internal readonly record struct LayerDraw(int Tab, float Dx, float Alpha)
{
    internal const int Frozen = -1;
}

/// <summary>The display this frame, in scene coordinates: frost under the browser box, the view's layers, the main-page overlay.</summary>
internal sealed record DisplayDraw(SKRect Browser, float Radius, float Border, float Opacity, SKRect View, SKRect Overlay, IReadOnlyList<LayerDraw> Layers);

/// <summary>CSS cubic-bezier timing.</summary>
internal readonly record struct CubicBezier(double X1, double Y1, double X2, double Y2)
{
    internal double Solve(double x)
    {
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double err = Sample(X1, X2, t) - x;
            double d = SampleDerivative(X1, X2, t);
            if (Math.Abs(err) < 1e-6 || Math.Abs(d) < 1e-6)
            {
                break;
            }

            t = Math.Clamp(t - (err / d), 0, 1);
        }

        return Sample(Y1, Y2, t);
    }

    private static double Sample(double a, double b, double t) => (((1 - (3 * b) + (3 * a)) * t + ((3 * b) - (6 * a))) * t + (3 * a)) * t;

    private static double SampleDerivative(double a, double b, double t) => (3 * (1 - (3 * b) + (3 * a)) * t * t) + (2 * ((3 * b) - (6 * a)) * t) + (3 * a);
}

/// <summary>macOS virtual key codes (ANSI) to Windows key codes, for the keys the address bar needs.</summary>
internal static class KeyCodes
{
    private static readonly Dictionary<char, int> MacCodes = new()
    {
        ['a'] = 0, ['s'] = 1, ['d'] = 2, ['f'] = 3, ['h'] = 4, ['g'] = 5, ['z'] = 6, ['x'] = 7, ['c'] = 8, ['v'] = 9, ['b'] = 11, ['q'] = 12,
        ['w'] = 13, ['e'] = 14, ['r'] = 15, ['y'] = 16, ['t'] = 17, ['1'] = 18, ['2'] = 19, ['3'] = 20, ['4'] = 21, ['6'] = 22, ['5'] = 23,
        ['='] = 24, ['9'] = 25, ['7'] = 26, ['-'] = 27, ['8'] = 28, ['0'] = 29, [']'] = 30, ['o'] = 31, ['u'] = 32, ['['] = 33, ['i'] = 34,
        ['p'] = 35, ['l'] = 37, ['j'] = 38, ['\''] = 39, ['k'] = 40, [';'] = 41, ['\\'] = 42, [','] = 43, ['/'] = 44, ['n'] = 45, ['m'] = 46,
        ['.'] = 47, [' '] = 49, ['\r'] = 36,
    };

    /// <summary>Gets the mac key code and whether Shift is needed for a character.</summary>
    internal static (int Code, bool Shift, char Unmodified) Mac(char ch) => ch switch
    {
        ':' => (41, true, ';'),
        _ when char.IsUpper(ch) => (MacCodes[char.ToLowerInvariant(ch)], true, char.ToLowerInvariant(ch)),
        _ => (MacCodes[ch], false, ch),
    };

    internal static int Windows(int mac, char unmodified) => mac switch
    {
        36 => 0x0D,
        48 => 0x09,
        49 => 0x20,
        51 => 0x08,
        53 => 0x1B,
        117 => 0x2E,
        123 => 0x25,
        124 => 0x27,
        125 => 0x28,
        126 => 0x26,
        _ when unmodified is >= 'a' and <= 'z' => char.ToUpperInvariant(unmodified),
        _ when unmodified is >= '0' and <= '9' => unmodified,
        _ => unmodified switch { '.' => 0xBE, '/' => 0xBF, ';' => 0xBA, '-' => 0xBD, '=' => 0xBB, ',' => 0xBC, '\'' => 0xDE, '[' => 0xDB, ']' => 0xDD, '\\' => 0xDC, _ => 0 },
    };
}
