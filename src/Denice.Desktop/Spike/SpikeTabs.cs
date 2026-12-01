// Copyright (c) Denice.ai. All rights reserved.

// SPIKE (throwaway, issue #85): browser in page control. Not production code; no tests; macOS only.
#pragma warning disable

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.Desktop.Spike;

/// <summary>
/// The spike's "second browser instance": one CEF request context (its own on-disk profile) whose tabs are CEF browsers
/// sharing the one CEF runtime. Tabs render offscreen into their own GPU layers; the main page's controls (divs) say where
/// each view is, and which tab each view shows. Enabled only when DENICE_SPIKE_DIR names the spike's folder.
/// </summary>
internal sealed class SpikeTabs
{
    private readonly Dictionary<int, Tab> _tabs = [];
    private readonly Dictionary<int, ViewSlot> _views = [];
    private readonly StreamWriter _log;
    private readonly HttpListener _server;
    private readonly long _start = Stopwatch.GetTimestamp();
    private IChromiumHost? _host;
    private CefRequestContext? _context;
    private string? _rootCache;
    private bool _hibernating;

    private SpikeTabs(string dir, bool restore)
    {
        Dir = dir;
        Restore = restore;
        Directory.CreateDirectory(Path.Combine(dir, "out"));
        _log = new StreamWriter(Path.Combine(dir, "out", restore ? "host-restore.log" : "host-run.log"), append: false) { AutoFlush = true };
        int port = 18765; // fixed: storage is keyed by origin, so the restored run must serve the same origin
        _server = new HttpListener();
        _server.Prefixes.Add($"http://localhost:{port}/");
        _server.Start();
        Port = port;
        _ = Task.Run(Serve);
        Log($"spike start dir={dir} restore={restore} port={port} pid={Environment.ProcessId}");
    }

    /// <summary>Gets the spike, or null when the run is not a spike run.</summary>
    internal static SpikeTabs? Current { get; } = CreateFromEnvironment();

    internal string Dir { get; }

    internal bool Restore { get; }

    internal int Port { get; }

    internal Uri MainUrl => new($"http://localhost:{Port}/main.html{(Restore ? "?restore=1" : string.Empty)}");

    internal DesktopFrames? Frames { get; set; }

    internal CefBrowser? Main { get; set; }

    internal bool Finished { get; private set; }

    internal bool HasOpenTabs => _tabs.Values.Any(t => t.Browser is not null || !t.Closed);

    internal string ManifestPath => Path.Combine(Dir, "hibernate", "manifest.json");

    private static SpikeTabs? CreateFromEnvironment()
    {
        string? dir = Environment.GetEnvironmentVariable("DENICE_SPIKE_DIR");
        return string.IsNullOrEmpty(dir) ? null : new SpikeTabs(dir, Environment.GetEnvironmentVariable("DENICE_SPIKE_RESTORE") == "1");
    }

    internal void Log(string text)
    {
        double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        lock (_log)
        {
            _log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{ms,10:F1} {text}"));
        }
    }

    internal void Attach(IChromiumHost host) => _host = host;

    private Action<double, double, bool>? _injector;
    private (double X, double Y)? _clickTarget;
    private long _injectAt;
    private bool _osMouseSeen;
    private bool _injected;
    private int _injectStep;

    internal void SetClickInjector(Action<double, double, bool> injector) => _injector = injector;

    internal void NoteOsMouse() => _osMouseSeen = true;

    /// <summary>Main loop tick: when the driver's OS click did not arrive in 6 s, post one into the app's Cocoa queue.</summary>
    internal void Tick()
    {
        if (_clickTarget is not { } target || _injector is null || Stopwatch.GetTimestamp() < _injectAt)
        {
            return;
        }

        if (_osMouseSeen && _injectStep == 0)
        {
            _clickTarget = null;
            return;
        }

        if (_injectStep == 0)
        {
            Log(string.Create(CultureInfo.InvariantCulture, $"no OS click arrived in 6 s (screen locked?); posting mouse down/up NSEvents into the app's Cocoa queue at scene {target.X:F0},{target.Y:F0}"));
            _injected = true;
            _injector(target.X, target.Y, false);
            _injectStep = 1;
            _injectAt = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 10);
        }
        else
        {
            _injector(target.X, target.Y, true);
            _clickTarget = null;
        }
    }

    internal void SetRootCache(string root) => _rootCache = root;

    /// <summary>Gets the spike's own CEF root cache (profile) folder, so the spike never touches the user's profile.</summary>
    internal string CacheRoot => Path.Combine(Dir, "cef-profile");

    /// <summary>Wraps the main browser so the window's mouse input reaches the view under the pointer.</summary>
    internal IPlatformBrowser Route(IPlatformBrowser main) => new InputRouter(this, main);

    /// <summary>A console message from the main page: "SPIKE {json}" is a host command.</summary>
    internal bool OnMainConsole(string message)
    {
        if (!message.StartsWith("SPIKE ", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            Command(JsonNode.Parse(message[6..])!.AsObject());
        }
        catch (Exception error)
        {
            Log("command failed: " + error);
            Emit(new JsonObject { ["type"] = "error", ["text"] = error.Message });
        }

        return true;
    }

    /// <summary>Closes every tab (before CEF shuts down).</summary>
    internal void CloseAll()
    {
        foreach (Tab tab in _tabs.Values)
        {
            tab.Browser?.GetHost().CloseBrowser(true);
        }
    }

    internal void ReleaseContext()
    {
        _context?.Dispose();
        _context = null;
        try
        {
            _server.Stop();
        }
        catch (Exception)
        {
        }
    }

    private void Command(JsonObject c)
    {
        string cmd = (string)c["cmd"]!;
        if (cmd != "views")
        {
            Log("cmd " + c.ToJsonString());
        }

        switch (cmd)
        {
            case "views":
                foreach (JsonNode? v in c["views"]!.AsArray())
                {
                    int id = (int)v!["id"]!;
                    var rect = SKRect.Create((float)(double)v["x"]!, (float)(double)v["y"]!, (float)(double)v["w"]!, (float)(double)v["h"]!);
                    ViewSlot slot = _views.TryGetValue(id, out ViewSlot? s) ? s : _views[id] = new ViewSlot(id);
                    if (slot.Rect != rect)
                    {
                        slot.Rect = rect;
                        if (slot.TabId is int tabId && _tabs.TryGetValue(tabId, out Tab? shown))
                        {
                            Resize(shown, rect);
                        }
                    }
                }

                PublishViews();
                break;
            case "create":
                Create((int)c["tab"]!, (string)c["url"]!, c["view"] is { } view ? (int)view : null);
                break;
            case "show":
                Show((int)c["view"]!, (int)c["tab"]!);
                break;
            case "swap":
                Swap((int)c["a"]!, (int)c["b"]!);
                break;
            case "navigate":
                _tabs[(int)c["tab"]!].Browser!.GetMainFrame().LoadUrl((string)c["url"]!);
                break;
            case "back":
                _tabs[(int)c["tab"]!].Browser!.GoBack();
                break;
            case "forward":
                _tabs[(int)c["tab"]!].Browser!.GoForward();
                break;
            case "history":
                EmitHistory(_tabs[(int)c["tab"]!]);
                break;
            case "type":
                TypeInto(_tabs[(int)c["tab"]!], (string)c["text"]!);
                break;
            case "wheel":
                Wheel(_tabs[(int)c["tab"]!], (int)c["dy"]!);
                break;
            case "measure":
                Measure((string)c["label"]!);
                break;
            case "await-click":
                AwaitClick((int)c["tab"]!);
                break;
            case "hibernate":
                Hibernate();
                break;
            case "restore":
                RestoreFromDisk();
                break;
            case "log":
                Log("page: " + (string)c["text"]!);
                break;
            case "done":
                Finished = true;
                break;
        }
    }

    private CefRequestContext Context()
    {
        if (_context is not null)
        {
            return _context;
        }

        // The second browser instance: ONE request context shared by every tab (cookies, storage, cache), as tabs of one
        // browser share them. "isolated" gives it its own on-disk profile under CEF's root cache path; the default shares
        // the global context (the spike's own CEF profile folder, see CacheRoot).
        string path = Environment.GetEnvironmentVariable("DENICE_SPIKE_CONTEXT") == "isolated" ? Path.Combine(_rootCache!, "spike-second-instance") : _rootCache!;
        if (path != _rootCache)
        {
            Directory.CreateDirectory(path);
            _context = CefRequestContext.CreateContext(new CefRequestContextSettings { CachePath = path, PersistSessionCookies = true }, null);
        }
        else
        {
            _context = CefRequestContext.GetGlobalContext();
        }

        Log("request context created at " + path);
        return _context;
    }

    private void Create(int id, string url, int? viewId)
    {
        var tab = new Tab(this, id) { Created = Stopwatch.GetTimestamp(), Url = url };
        SKRect rect = viewId is int v && _views.TryGetValue(v, out ViewSlot? slot) ? slot.Rect : SKRect.Create(0, 0, 480, 320);
        tab.Width = Math.Max(1, (int)Math.Round(rect.Width));
        tab.Height = Math.Max(1, (int)Math.Round(rect.Height));
        _tabs[id] = tab;
        if (viewId is int vv)
        {
            Assign(vv, id);
        }
        else
        {
            tab.HideAfterFirstFrame = true;
        }

        var window = CefWindowInfo.Create();
        window.SetAsWindowless(nint.Zero, true);
        window.SharedTextureEnabled = true;
        window.RuntimeStyle = CefRuntimeStyle.Alloy;
        var settings = new CefBrowserSettings { WindowlessFrameRate = 60, BackgroundColor = new CefColor(255, 255, 255, 255) };
        tab.Pending = "create";
        tab.PendingSince = tab.Created;
        CefBrowserHost.CreateBrowser(window, tab.Client, settings, url, null, Context());
        Log($"tab {id} create requested {tab.Width}x{tab.Height} {url}");
    }

    private void Assign(int viewId, int tabId)
    {
        ViewSlot slot = _views.TryGetValue(viewId, out ViewSlot? s) ? s : _views[viewId] = new ViewSlot(viewId);
        foreach (ViewSlot other in _views.Values)
        {
            if (other.TabId == tabId && other != slot)
            {
                other.TabId = null;
            }
        }

        slot.TabId = tabId;
        PublishViews();
    }

    private void Show(int viewId, int tabId)
    {
        long t0 = Stopwatch.GetTimestamp();
        ViewSlot slot = _views[viewId];
        int? previous = slot.TabId;
        Assign(viewId, tabId);
        Tab tab = _tabs[tabId];
        tab.Pending = $"show in view {viewId}";
        tab.PendingSince = t0;
        Reveal(tab, slot.Rect);
        if (previous is int p && p != tabId && !_views.Values.Any(v => v.TabId == p))
        {
            _tabs[p].Browser?.GetHost().WasHidden(true);
            _tabs[p].Hidden = true;
            Log($"tab {p} hidden");
        }
    }

    private void Swap(int a, int b)
    {
        long t0 = Stopwatch.GetTimestamp();
        ViewSlot va = _views[a];
        ViewSlot vb = _views[b];
        (va.TabId, vb.TabId) = (vb.TabId, va.TabId);
        PublishViews();
        foreach (ViewSlot slot in new[] { va, vb })
        {
            if (slot.TabId is int id)
            {
                Tab tab = _tabs[id];
                tab.Pending = $"swap into view {slot.Id}";
                tab.PendingSince = t0;
                Reveal(tab, slot.Rect);
            }
        }
    }

    private void Reveal(Tab tab, SKRect rect)
    {
        CefBrowserHost? host = tab.Browser?.GetHost();
        if (tab.Hidden)
        {
            host?.WasHidden(false);
            tab.Hidden = false;
        }

        Resize(tab, rect);
        host?.Invalidate(CefPaintElementType.View);
    }

    private void Resize(Tab tab, SKRect rect)
    {
        int w = Math.Max(1, (int)Math.Round(rect.Width));
        int h = Math.Max(1, (int)Math.Round(rect.Height));
        if (w != tab.Width || h != tab.Height)
        {
            tab.Width = w;
            tab.Height = h;
            tab.Browser?.GetHost().WasResized();
        }
    }

    private void PublishViews()
    {
        var list = new List<EmbeddedView>();
        foreach (ViewSlot v in _views.Values)
        {
            if (v.TabId is int id)
            {
                list.Add(new EmbeddedView(id, v.Rect));
            }
        }

        Frames?.SetEmbedded(list);
    }

    /// <summary>A tab's frame arrived (main thread, inside CEF's paint callback).</summary>
    private void OnTabFrame(Tab tab, int width, int height, SKRect visible)
    {
        if (tab.Pending is { } what && (int)visible.Width == tab.Width && (int)visible.Height == tab.Height)
        {
            double ms = Stopwatch.GetElapsedTime(tab.PendingSince).TotalMilliseconds;
            tab.Pending = null;
            Log(string.Create(CultureInfo.InvariantCulture, $"tab {tab.Id} first matching frame after {what}: {ms:F1} ms ({width}x{height} visible {visible.Width}x{visible.Height})"));
            Emit(new JsonObject { ["type"] = "frame", ["tab"] = tab.Id, ["what"] = what, ["ms"] = Math.Round(ms, 1) });
        }
    }

    private void OnTabConsole(Tab tab, string message)
    {
        if (message.StartsWith("TAB ", StringComparison.Ordinal))
        {
            JsonObject state = JsonNode.Parse(message[4..])!.AsObject();
            tab.LastState = state;
            if (tab.AwaitingClick && state["clicks"] is { } clicks && (int)clicks > tab.ClicksBefore)
            {
                tab.AwaitingClick = false;
                string via = _injected ? "an NSEvent posted into the app's own Cocoa event queue (screen locked: macOS gives no app hardware clicks)" : "a hardware-level OS click (CGEvent)";
                Log($"tab {tab.Id} received a mouse click via {via}: {state.ToJsonString()}");
                Emit(new JsonObject { ["type"] = "clicked", ["tab"] = tab.Id, ["via"] = via, ["state"] = state.DeepClone() });
            }

            Emit(new JsonObject { ["type"] = "tab", ["tab"] = tab.Id, ["state"] = state.DeepClone() });
        }
        else
        {
            Log($"tab {tab.Id} console: {message}");
        }
    }

    private void AwaitClick(int tabId)
    {
        Tab tab = _tabs[tabId];
        tab.AwaitingClick = true;
        tab.ClicksBefore = tab.LastState?["clicks"] is { } c ? (int)c : 0;
        ViewSlot? slot = _views.Values.FirstOrDefault(v => v.TabId == tabId);
        if (slot is not null && tab.LastState?["btn"] is JsonObject btn)
        {
            double x = slot.Rect.Left + (double)btn["x"]! + ((double)btn["w"]! / 2);
            double y = slot.Rect.Top + (double)btn["y"]! + ((double)btn["h"]! / 2);

            // The external driver reads this line and posts a real OS mouse click at that scene point.
            Log(string.Create(CultureInfo.InvariantCulture, $"CLICK_TARGET {x:F0} {y:F0}"));
            File.WriteAllText(Path.Combine(Dir, "out", "click-target.txt"), string.Create(CultureInfo.InvariantCulture, $"{x:F0} {y:F0}"));
            _clickTarget = (x, y);
            _injectAt = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 6);
            _osMouseSeen = false;
        }
    }

    private void TypeInto(Tab tab, string text)
    {
        CefBrowserHost host = tab.Browser!.GetHost();
        if (tab.LastState?["field"] is JsonObject field)
        {
            int x = (int)((double)field["x"]! + 10);
            int y = (int)((double)field["y"]! + ((double)field["h"]! / 2));
            host.SendMouseClickEvent(new CefMouseEvent(x, y, CefEventFlags.None), CefMouseButtonType.Left, false, 1);
            host.SendMouseClickEvent(new CefMouseEvent(x, y, CefEventFlags.None), CefMouseButtonType.Left, true, 1);
        }

        host.SetFocus(true);
        foreach (char ch in text)
        {
            host.SendKeyEvent(new CefKeyEvent { EventType = CefKeyEventType.Char, Character = ch, UnmodifiedCharacter = ch, WindowsKeyCode = ch });
        }

        Log($"tab {tab.Id} typed '{text}' through CEF key events");
    }

    private void Wheel(Tab tab, int dy)
    {
        CefBrowserHost host = tab.Browser!.GetHost();
        host.SendMouseWheelEvent(new CefMouseEvent(tab.Width / 2, tab.Height / 2, CefEventFlags.None), 0, -dy);
        Log($"tab {tab.Id} wheel {dy}");
    }

    private void EmitHistory(Tab tab)
    {
        var entries = new JsonArray();
        var visitor = new HistoryVisitor(entries);
        tab.Browser!.GetHost().GetNavigationEntries(visitor, false);
        var result = new JsonObject
        {
            ["type"] = "history",
            ["tab"] = tab.Id,
            ["entries"] = entries,
            ["canGoBack"] = tab.Browser.CanGoBack,
            ["canGoForward"] = tab.Browser.CanGoForward,
        };
        Log("history " + result.ToJsonString());
        Emit(result);
    }

    private JsonObject Measure(string label)
    {
        using var self = Process.GetCurrentProcess();
        self.Refresh();
        int children = 0;
        try
        {
            using var ps = Process.Start(new ProcessStartInfo("/bin/ps", "-A -o ppid=") { RedirectStandardOutput = true })!;
            string all = ps.StandardOutput.ReadToEnd();
            ps.WaitForExit();
            children = -1 + all.Split('\n').Count(l => l.Trim() == Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
            children = -1;
        }

        var m = new JsonObject
        {
            ["type"] = "measure",
            ["label"] = label,
            ["tabs"] = _tabs.Count,
            ["rssMB"] = Math.Round(self.WorkingSet64 / 1048576.0, 1),
            ["threads"] = self.Threads.Count,
            ["childProcesses"] = children,
            ["pid"] = Environment.ProcessId,
            ["ms"] = Math.Round(Stopwatch.GetElapsedTime(_start).TotalMilliseconds),
        };
        Log("measure " + m.ToJsonString());
        Emit(m);
        return m;
    }

    private void Hibernate()
    {
        // Everything CEF exposes about each tab, written to disk next to CEF's own on-disk profile (cookies, Local Storage,
        // Session Storage, cache), which CEF writes itself and flushes as the browsers close and CEF shuts down.
        _hibernating = true;
        var tabs = new JsonArray();
        foreach (Tab tab in _tabs.Values)
        {
            var entries = new JsonArray();
            tab.Browser!.GetHost().GetNavigationEntries(new HistoryVisitor(entries), false);
            tabs.Add(new JsonObject
            {
                ["id"] = tab.Id,
                ["url"] = tab.Browser.GetMainFrame().Url,
                ["view"] = _views.Values.FirstOrDefault(v => v.TabId == tab.Id)?.Id,
                ["entries"] = entries,
                ["canGoBack"] = tab.Browser.CanGoBack,
                ["stateBefore"] = tab.LastState?.DeepClone(),
            });
        }

        var manifest = new JsonObject { ["savedAt"] = DateTime.Now.ToString("O", CultureInfo.InvariantCulture), ["tabs"] = tabs };
        Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath)!);
        File.WriteAllText(ManifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log("hibernate manifest written " + ManifestPath);
        Context().GetCookieManager(null).FlushStore(new Completion(() =>
        {
            Log("cookie store flushed");
            Emit(new JsonObject { ["type"] = "hibernated", ["manifest"] = ManifestPath });
            Finished = true;
        }));
    }

    private void RestoreFromDisk()
    {
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(ManifestPath))!.AsObject();
        Log("restore from " + ManifestPath);
        foreach (JsonNode? t in manifest["tabs"]!.AsArray())
        {
            int id = (int)t!["id"]!;
            int? view = t["view"] is { } v ? (int)v : null;
            Create(id, (string)t["url"]!, view);
        }

        Emit(new JsonObject { ["type"] = "manifest", ["manifest"] = manifest.DeepClone() });
    }

    private void Emit(JsonObject evt)
    {
        if (Main is not { } main)
        {
            return;
        }

        string json = evt.ToJsonString();
        main.GetMainFrame().ExecuteJavaScript($"window.spikeEvent && window.spikeEvent({json});", string.Empty, 0);
    }

    private void Serve()
    {
        string root = Path.Combine(Dir, "pages");
        while (_server.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = _server.GetContext();
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                string name = ctx.Request.Url!.AbsolutePath.TrimStart('/');
                string path = Path.Combine(root, string.IsNullOrEmpty(name) ? "main.html" : name);
                if (!File.Exists(path))
                {
                    ctx.Response.StatusCode = 404;
                }
                else
                {
                    byte[] body = File.ReadAllBytes(path);
                    ctx.Response.ContentType = path.EndsWith(".html", StringComparison.Ordinal) ? "text/html; charset=utf-8" : "application/octet-stream";
                    ctx.Response.Headers["Cache-Control"] = "no-store";
                    ctx.Response.OutputStream.Write(body);
                }

                ctx.Response.Close();
            }
            catch (Exception error)
            {
                Log("serve failed " + error.Message);
            }
        }
    }

    private sealed class ViewSlot(int id)
    {
        internal int Id => id;

        internal SKRect Rect { get; set; }

        internal int? TabId { get; set; }
    }

    private sealed class Completion(Action done) : CefCompletionCallback
    {
        protected override void OnComplete() => done();
    }

    private sealed class HistoryVisitor(JsonArray entries) : CefNavigationEntryVisitor
    {
        protected override bool Visit(CefNavigationEntry entry, bool current, int index, int total)
        {
            entries.Add(new JsonObject { ["index"] = index, ["url"] = entry.Url, ["title"] = entry.Title, ["current"] = current });
            return true;
        }
    }

    /// <summary>One tab: a CEF browser in the shared request context, with its own client, renderer and GPU layer.</summary>
    private sealed class Tab : IPlatformBrowserFrameSink
    {
        private readonly SpikeTabs _owner;

        internal Tab(SpikeTabs owner, int id)
        {
            _owner = owner;
            Id = id;
            Client = new TabClient(this);
        }

        internal int Id { get; }

        internal TabClient Client { get; }

        internal CefBrowser? Browser { get; set; }

        internal bool Closed { get; set; }

        internal int Width { get; set; }

        internal int Height { get; set; }

        internal string? Url { get; set; }

        internal long Created { get; set; }

        internal string? Pending { get; set; }

        internal long PendingSince { get; set; }

        internal bool Hidden { get; set; }

        internal bool HideAfterFirstFrame { get; set; }

        internal JsonObject? LastState { get; set; }

        internal bool AwaitingClick { get; set; }

        internal int ClicksBefore { get; set; }

        internal SpikeTabs Owner => _owner;

        public void OnAcceleratedFrame(scoped in BrowserGpuBuffer buffer, int format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup)
        {
            if (popup || _owner.Frames is not { } frames || !DesktopFrames.TryVisible(width, height, visibleX, visibleY, visibleWidth, visibleHeight, out SKRect visible))
            {
                return;
            }

            frames.ImportTab(Id, in buffer, format, width, height, visible);
            _owner.OnTabFrame(this, width, height, visible);
            if (HideAfterFirstFrame)
            {
                HideAfterFirstFrame = false;
                Hidden = true;
                Browser?.GetHost().WasHidden(true);
            }
        }

        public void OnPopup(bool visible, int x, int y, int width, int height)
        {
        }

        internal void Console(string message) => _owner.OnTabConsole(this, message);
    }

    private sealed class TabClient(Tab tab) : CefClient
    {
        private readonly TabRenderer _renderer = new(tab);
        private readonly TabLife _life = new(tab);
        private readonly TabDisplay _display = new(tab);

        protected override CefRenderHandler GetRenderHandler() => _renderer;

        protected override CefLifeSpanHandler GetLifeSpanHandler() => _life;

        protected override CefDisplayHandler GetDisplayHandler() => _display;
    }

    private sealed class TabLife(Tab tab) : CefLifeSpanHandler
    {
        protected override void OnAfterCreated(CefBrowser browser)
        {
            tab.Browser = browser;
            tab.Owner.Log($"tab {tab.Id} created (browser id {browser.Identifier})");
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
        protected override bool OnConsoleMessage(CefBrowser browser, CefLogSeverity level, string message, string source, int line)
        {
            tab.Console(message);
            return true;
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

    /// <summary>Hit-tests the window's mouse input: inside a view it goes to that view's tab, otherwise to the main page.</summary>
    private sealed class InputRouter(SpikeTabs spike, IPlatformBrowser main) : IPlatformBrowser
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
            if (Hit(x, y) is { } hit)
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
            spike.Log($"OS mouse {(mouseUp ? "up" : "down")} button {button} at scene {x},{y}");
            if (!spike._injected)
            {
                spike.NoteOsMouse();
            }

            if (Hit(x, y) is { } hit)
            {
                spike.Log($"OS mouse {(mouseUp ? "up" : "down")} at scene {x},{y} routed to tab {hit.Tab} at {hit.X},{hit.Y}");
                hit.Host.SetFocus(true);
                hit.Host.SendMouseClickEvent(new CefMouseEvent(hit.X, hit.Y, CefEventFlags.None), (CefMouseButtonType)button, mouseUp, clickCount);
            }
            else
            {
                main.MouseClick(x, y, button, mouseUp, clickCount);
            }
        }

        public void MouseWheel(int x, int y, int deltaX, int deltaY)
        {
            if (Hit(x, y) is { } hit)
            {
                hit.Host.SendMouseWheelEvent(new CefMouseEvent(hit.X, hit.Y, CefEventFlags.None), deltaX, deltaY);
            }
            else
            {
                main.MouseWheel(x, y, deltaX, deltaY);
            }
        }

        private (CefBrowserHost Host, int X, int Y, int Tab)? Hit(int x, int y)
        {
            foreach (ViewSlot v in spike._views.Values)
            {
                if (v.TabId is int id && v.Rect.Contains(x, y) && spike._tabs.TryGetValue(id, out Tab? tab) && tab.Browser is { } browser)
                {
                    return (browser.GetHost(), x - (int)v.Rect.Left, y - (int)v.Rect.Top, id);
                }
            }

            return null;
        }
    }
}

/// <summary>A tab shown at a rectangle of the scene.</summary>
internal readonly record struct EmbeddedView(int Tab, SKRect Destination);

/// <summary>A tab layer drawn by the window: the tab's visible source and where it lands in the scene.</summary>
internal readonly record struct EmbeddedDraw(int Tab, SKRect Source, SKRect Destination);
