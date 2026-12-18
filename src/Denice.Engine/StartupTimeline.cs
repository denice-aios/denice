// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The one startup timeline (<see cref="IStartupTimeline"/>): elapsed whole milliseconds from its zero on the lookup's
/// clock, each moment written once through the given writer as <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>.
/// Creating it writes <c>main</c> at zero; <c>ready</c> ends the start, after which only <c>show-finished</c> is written;
/// <c>failed</c> ends it with nothing more written. A listener may hear <c>show-finished</c>, once, after its line is
/// written: what waits for the boot show (a diagnostics run) starts from it. It is made by the registered
/// <see cref="StartupTimelineMaker"/>.
/// </summary>
public sealed class StartupTimeline : IStartupTimeline
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);
    private readonly long _zero;
    private readonly Action<string> _write;
    private readonly Action _showFinished;
    private volatile bool _over;
    private bool _failed;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupTimeline"/> class, sets the run's clock to count from the same
    /// zero (a run's output lines count from its start's zero, as its startup lines do), and writes its <c>main</c> line at
    /// zero. Made only in the assembly's Register method, by the <see cref="StartupTimelineMaker"/> it registers.
    /// </summary>
    /// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
    /// <param name="write">Writes one line of run output.</param>
    /// <param name="showFinished">Called once, on the thread that records it, after the <c>show-finished</c> line is written.</param>
    internal StartupTimeline(long zero, Action<string> write, Action showFinished)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(showFinished);
        ServiceLookup.Get<RunClock>().CountFrom(zero);
        _zero = zero;
        _write = write;
        _showFinished = showFinished;
        Write("main", 0);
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

            Write("show-finished", (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(_zero).TotalMilliseconds);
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
            Write(name, (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(_zero).TotalMilliseconds);
        }
    }

    private void Write(string name, long milliseconds) =>
        _write(string.Create(CultureInfo.InvariantCulture, $"startup event={name} ms={milliseconds}"));
}
