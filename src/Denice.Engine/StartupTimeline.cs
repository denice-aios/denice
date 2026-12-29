// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine;

/// <summary>
/// The one startup timeline (<see cref="IStartupTimeline"/>): elapsed whole milliseconds from its zero on the lookup's
/// clock, each moment written once through the given writer as <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>.
/// Creating it writes <c>main</c> at zero and follows the composition's <see cref="IStartupOnline"/>, the start's one
/// committed transition: only that writes <c>ready</c> and then the <c>thump</c>. <c>ready</c> ends the start, after which only the boot show's <c>thump</c> and
/// <c>show-finished</c> are written; <c>failed</c> ends it with nothing more written. A listener may hear each of them,
/// once, after its line is written: a diagnostics run starts from the <c>thump</c> (Tim: the run starts right after the
/// thump, as the opening that follows it hides no setup), and what waits for the boot show's end starts from
/// <c>show-finished</c>. It is made by the registered
/// <see cref="StartupTimelineMaker"/>.
/// </summary>
public sealed class StartupTimeline : IStartupTimeline
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _written = new(StringComparer.Ordinal);
    private readonly long _zero;
    private readonly Action<string> _write;
    private readonly Action _showFinished;
    private readonly Action _thumped;
    private volatile bool _over;
    private bool _failed;
    private long _onlineAt = long.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupTimeline"/> class and writes its <c>main</c> line at zero. Made
    /// only in the assembly's Register method, by the <see cref="StartupTimelineMaker"/> it registers.
    /// </summary>
    /// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
    /// <param name="write">Writes one line of run output.</param>
    /// <param name="showFinished">Called once, on the thread that records it, after the <c>show-finished</c> line is written.</param>
    internal StartupTimeline(long zero, Action<string> write, Action showFinished)
        : this(zero, write, showFinished, () => { })
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupTimeline"/> class and writes its <c>main</c> line at zero, with a
    /// listener for each of the boot show's moments after the start.
    /// </summary>
    /// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
    /// <param name="write">Writes one line of run output.</param>
    /// <param name="showFinished">Called once, on the thread that records it, after the <c>show-finished</c> line is written.</param>
    /// <param name="thumped">Called once, on the thread that records it, after the <c>thump</c> line is written.</param>
    internal StartupTimeline(long zero, Action<string> write, Action showFinished, Action thumped)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(showFinished);
        ArgumentNullException.ThrowIfNull(thumped);
        _zero = zero;
        _write = write;
        _showFinished = showFinished;
        _thumped = thumped;
        Write("main", 0);
        ServiceLookup.Get<IStartupOnline>().WhenOnline(Online);
    }

    /// <inheritdoc />
    public long? OnlineAtNanoseconds => Interlocked.Read(ref _onlineAt) is var at && at != long.MinValue ? at : null;

    /// <inheritdoc />
    public void FirstFrame() => Record("first-frame", false);

    /// <inheritdoc />
    public void FellBack() => Record("fallback", false);

    /// <inheritdoc />
    public void Failed() => Record("failed", true);

    /// <inheritdoc />
    public void ShowFinished()
    {
        if (After("show-finished"))
        {
            _showFinished();
        }
    }

    // The committed transition: keeps its moment, writes ready (ending the start) and then the thump, both at that moment
    // however late they are published. A start that already failed writes neither.
    private void Online(long atNanoseconds)
    {
        lock (_gate)
        {
            if (_failed)
            {
                return;
            }
        }

        _ = Interlocked.CompareExchange(ref _onlineAt, atNanoseconds, long.MinValue);
        long at = MillisecondsAt(atNanoseconds);
        Record("ready", true, at);
        Thump(at);
    }

    // The thump, once, after ready, at the transition's moment; it starts what waits for it.
    private void Thump(long milliseconds)
    {
        if (After("thump", milliseconds))
        {
            _thumped();
        }
    }

    // A moment in host nanoseconds of the run's clock, as milliseconds from the start's zero.
    private long MillisecondsAt(long nanoseconds)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long timestamp = checked((long)((Int128)nanoseconds * clock.TimestampFrequency / 1_000_000_000));
        return (long)clock.GetElapsedTime(_zero, timestamp).TotalMilliseconds;
    }

    private long Now() => (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(_zero).TotalMilliseconds;

    /// <summary>Writes one of the boot show's moments after the start, once, unless the start failed.</summary>
    private bool After(string name) => After(name, Now());

    private bool After(string name, long milliseconds)
    {
        lock (_gate)
        {
            if (_failed || !_written.Add(name))
            {
                return false;
            }

            Write(name, milliseconds);
            return true;
        }
    }

    private void Record(string name, bool ends) => Record(name, ends, null);

    private void Record(string name, bool ends, long? milliseconds)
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
            Write(name, milliseconds ?? Now());
        }
    }

    private void Write(string name, long milliseconds) =>
        _write(string.Create(CultureInfo.InvariantCulture, $"startup event={name} ms={milliseconds}"));
}
