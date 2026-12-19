// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// What a failing allocation window shows: the steps (a converter's pulls, a fog's frames) that allocated and how much,
/// and the runtime's own events (JIT and tiered compilation, type and assembly loads, GC) in time order between each
/// window's start and end marks, so a one-time runtime step can be told from an allocation in the measured code. A test
/// measures each step into the array <see cref="BeginWindow"/> returns, which allocates nothing.
/// </summary>
internal sealed class AllocationEvidence : EventListener
{
    private const string RuntimeSource = "Microsoft-Windows-DotNETRuntime";

    // GC (0x1), Loader (0x8), Jit (0x10), Compilation (0x1000000000, tiered compilation) and TypeDiagnostic (0x8000000000).
    private const long RuntimeKeywords = 0x1 | 0x8 | 0x10 | 0x10_0000_0000 | 0x80_0000_0000;

    // Over the runtime's 100 KB allocation-tick threshold: allocating it raises a GC allocation tick event.
    private const int FenceBytes = 256 * 1024;

    // How long the end of a window waits for the runtime's events from it, which arrive on the listener's own thread.
    private static readonly TimeSpan EventDelivery = TimeSpan.FromSeconds(5);

    private readonly ConcurrentQueue<EventWrittenEventArgs> _events = new();
    private readonly List<string> _windows = [];
    private string _step = string.Empty;
    private long[] _steps = [];
    private string[] _path = [];
    private WindowMarks? _marks;
    private int _window;
    private int _pathCompilations;
    private int _compilationsAtBegin;
    private long _latestRuntimeEvent;
    private long _lastEnd;

    private AllocationEvidence()
    {
    }

    /// <summary>
    /// Gets a value indicating whether the last window's runtime events all arrived and none of them compiled a method of
    /// the measured path.
    /// </summary>
    internal bool Settled { get; private set; }

    public override void Dispose()
    {
        _marks?.Dispose();
        base.Dispose();
    }

    /// <summary>Starts listening to the runtime's events.</summary>
    /// <param name="step">What one measured step is called in the record ("pull", "frame").</param>
    /// <param name="steps">The steps in one window.</param>
    /// <param name="path">The full names of the types every step runs through: a compilation of one of their methods during a
    /// window means the path has not settled.</param>
    /// <returns>The evidence, listening.</returns>
    internal static AllocationEvidence Start(string step, int steps, string[] path)
    {
        var evidence = new AllocationEvidence { _step = step, _steps = new long[steps], _path = path };
        evidence._marks = new WindowMarks();
        return evidence;
    }

    /// <summary>Marks a window's start.</summary>
    /// <returns>The array each step's allocated bytes go into, cleared.</returns>
    internal long[] BeginWindow()
    {
        _compilationsAtBegin = Volatile.Read(ref _pathCompilations);
        _marks?.Begin(_window);
        Array.Clear(_steps);
        return _steps;
    }

    /// <summary>Marks a window's end, waits for its runtime events and records it.</summary>
    /// <param name="allocated">The bytes the window allocated in all.</param>
    internal void EndWindow(long allocated)
    {
        _marks?.End(_window, allocated);

        // The runtime's events arrive in time order on the listener's thread, so once one stamped after the window's end
        // mark has arrived, all of the window's have. A large array's allocation tick is one, whatever else runs.
        long ended = Volatile.Read(ref _lastEnd);
        _ = GC.AllocateUninitializedArray<byte>(FenceBytes);
        bool delivered = SpinWait.SpinUntil(() => Volatile.Read(ref _latestRuntimeEvent) >= ended, EventDelivery);
        int compilations = Volatile.Read(ref _pathCompilations) - _compilationsAtBegin;
        Settled = delivered && compilations == 0;
        string[] allocating = [.. _steps.Select((bytes, step) => (bytes, step)).Where(entry => entry.bytes != 0).Select(entry => string.Create(CultureInfo.InvariantCulture, $"{_step} {entry.step}: {entry.bytes} bytes"))];
        _windows.Add(string.Create(CultureInfo.InvariantCulture, $"window {_window}: {allocated} bytes{(allocating.Length == 0 ? string.Empty : "; " + string.Join(", ", allocating))}; {_step} path compiled {compilations} times{(delivered ? string.Empty : "; its events did not all arrive")}"));
        _window++;
    }

    /// <summary>Describes every window so far and the runtime events received, in time order.</summary>
    /// <returns>The description, one line each.</returns>
    internal string Describe()
    {
        EventWrittenEventArgs[] events = [.. _events.OrderBy(written => written.TimeStamp)];
        var lines = new List<string>(_windows) { string.Create(CultureInfo.InvariantCulture, $"runtime events received: {events.Length}, in time order (window marks included):") };
        lines.AddRange(events.Select(Line));
        return string.Join('\n', lines);
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (string.Equals(eventSource.Name, RuntimeSource, StringComparison.Ordinal))
        {
            EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)RuntimeKeywords);
        }
        else if (string.Equals(eventSource.Name, WindowMarks.SourceName, StringComparison.Ordinal))
        {
            EnableEvents(eventSource, EventLevel.Informational);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        _events.Enqueue(eventData);
        long stamp = eventData.TimeStamp.ToUniversalTime().Ticks;
        if (!string.Equals(eventData.EventSource.Name, RuntimeSource, StringComparison.Ordinal))
        {
            if (string.Equals(eventData.EventName, nameof(WindowMarks.End), StringComparison.Ordinal))
            {
                Volatile.Write(ref _lastEnd, stamp);
            }

            return;
        }

        if (string.Equals(eventData.EventName, "MethodLoadVerbose_V2", StringComparison.Ordinal)
            && eventData.PayloadNames?.IndexOf("MethodNamespace") is int at and >= 0
            && eventData.Payload?[at] is string type
            && Array.Exists(_path, path => type.StartsWith(path, StringComparison.Ordinal)))
        {
            _ = Interlocked.Increment(ref _pathCompilations);
        }

        long latest;
        do
        {
            latest = Volatile.Read(ref _latestRuntimeEvent);
        }
        while (stamp > latest && Interlocked.CompareExchange(ref _latestRuntimeEvent, stamp, latest) != latest);
    }

    private static string Line(EventWrittenEventArgs written)
    {
        string payload = written.PayloadNames is { } names && written.Payload is { } values
            ? string.Join(", ", names.Zip(values, (name, value) => name + "=" + Convert.ToString(value, CultureInfo.InvariantCulture)))
            : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{written.TimeStamp:HH:mm:ss.ffffff} {written.EventName} {payload}");
    }

    /// <summary>The start and end of each measured window, in the same event stream as the runtime's events.</summary>
    [EventSource(Name = SourceName)]
    private sealed class WindowMarks : EventSource
    {
        internal const string SourceName = "Denice-Tests-AllocationWindows";

        [Event(1, Level = EventLevel.Informational)]
        public void Begin(int window) => WriteEvent(1, window);

        [Event(2, Level = EventLevel.Informational)]
        public void End(int window, long allocated) => WriteEvent(2, window, allocated);
    }
}
