// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// The one startup timeline (<see cref="IStartupTimeline"/>): elapsed whole milliseconds from its zero on the injected
/// clock, each moment written once through the given writer as <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>.
/// Creating it writes <c>main</c> at zero; <c>ready</c> ends the start, after which only <c>show-finished</c> is written;
/// <c>failed</c> ends it with nothing more written. A listener may hear <c>show-finished</c>, once, after its line is
/// written: what waits for the boot show (a diagnostics run) starts from it.
/// </summary>
public sealed class StartupTimeline : IStartupTimeline
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly long _zero;
    private readonly Action<string> _write;
    private readonly Action _showFinished;
    private volatile bool _over;
    private bool _failed;

    private StartupTimeline(TimeProvider clock, long zero, Action<string> write, Action showFinished)
    {
        _clock = clock;
        _zero = zero;
        _write = write;
        _showFinished = showFinished;
        Write("main", 0);
    }

    /// <summary>Creates the timeline and writes its <c>main</c> line at zero.</summary>
    /// <param name="clock">The injected clock.</param>
    /// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
    /// <param name="write">Writes one line of run output.</param>
    /// <returns>The timeline.</returns>
    public static IStartupTimeline Create(TimeProvider clock, long zero, Action<string> write) => Create(clock, zero, write, static () => { });

    /// <summary>Creates the timeline, writes its <c>main</c> line at zero, and tells a listener when the boot show finishes.</summary>
    /// <param name="clock">The injected clock.</param>
    /// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
    /// <param name="write">Writes one line of run output.</param>
    /// <param name="showFinished">Called once, on the thread that records it, after the <c>show-finished</c> line is written.</param>
    /// <returns>The timeline.</returns>
    public static IStartupTimeline Create(TimeProvider clock, long zero, Action<string> write, Action showFinished)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(showFinished);
        return new StartupTimeline(clock, zero, write, showFinished);
    }

    /// <inheritdoc />
    public void FirstFrame() => Record("first-frame", false);

    /// <inheritdoc />
    public void Ready() => Record("ready", true);

    /// <inheritdoc />
    public void FellBack() => Record("fallback", false);

    /// <inheritdoc />
    public void Failed() => Record("failed", true);

    /// <inheritdoc />
    public void ShowFinished()
    {
        lock (_gate)
        {
            if (_failed || !_written.Add("show-finished"))
            {
                return;
            }

            Write("show-finished", (long)_clock.GetElapsedTime(_zero).TotalMilliseconds);
        }

        _showFinished();
    }

    private void Record(string name, bool ends)
    {
        // Checked before the lock: the frame loop records its first frame on every frame.
        if (_over)
        {
            return;
        }

        lock (_gate)
        {
            if (_over || !_written.Add(name))
            {
                return;
            }

            _over = ends;
            _failed = string.Equals(name, "failed", StringComparison.Ordinal);
            Write(name, (long)_clock.GetElapsedTime(_zero).TotalMilliseconds);
        }
    }

    private void Write(string name, long milliseconds) =>
        _write(string.Create(CultureInfo.InvariantCulture, $"startup event={name} ms={milliseconds}"));
}
