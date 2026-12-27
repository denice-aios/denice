// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The run's output lines as a native fixture observes them: the layer's console wrapped (<see cref="Tap"/>), so every line
/// still goes where it went and is also kept, and a fixture can wait for the first line that starts with a prefix, such as
/// the recording's movie origin or a synchronization marker's press. Thread-safe.
/// </summary>
internal sealed class RunLines
{
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];
    private readonly List<(string Prefix, TaskCompletionSource<string> Seen)> _waits = [];

    private RunLines()
    {
    }

    /// <summary>Gets the lines written so far, in order.</summary>
    internal IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    /// <summary>Wraps the layer's console, so the run's lines are kept as they are written.</summary>
    /// <param name="layer">The fixture's layer.</param>
    /// <returns>The kept lines.</returns>
    internal static RunLines Tap(TestLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var lines = new RunLines();
        _ = layer.Wrap<IConsole>(console => new TappedConsole(console, lines));
        return lines;
    }

    /// <summary>Reads a field's value from a run-output line of <c>name=value</c> fields, such as <c>timestamp</c>.</summary>
    /// <param name="line">The line.</param>
    /// <param name="name">The field's name.</param>
    /// <returns>The value, up to the next space.</returns>
    /// <exception cref="InvalidOperationException">The line has no such field.</exception>
    internal static string Field(string line, string name)
    {
        ArgumentNullException.ThrowIfNull(line);
        string key = " " + name + "=";
        int at = line.IndexOf(key, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new InvalidOperationException($"The line has no {name}: {line}");
        }

        int start = at + key.Length;
        int end = line.IndexOf(' ', start);
        return end < 0 ? line[start..] : line[start..end];
    }

    /// <summary>Gets the first line written that starts with a prefix, once it is written (at once when it was).</summary>
    /// <param name="prefix">The line's start.</param>
    /// <returns>The line.</returns>
    internal Task<string> FirstAsync(string prefix)
    {
        lock (_gate)
        {
            if (_lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) is { } line)
            {
                return Task.FromResult(line);
            }

            var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits.Add((prefix, seen));
            return seen.Task;
        }
    }

    /// <summary>Gets the first line written that starts with a prefix.</summary>
    /// <param name="prefix">The line's start.</param>
    /// <returns>The line.</returns>
    /// <exception cref="InvalidOperationException">No such line was written.</exception>
    internal string First(string prefix) =>
        Lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal)) ?? throw new InvalidOperationException("The run wrote no line starting " + prefix);

    /// <summary>
    /// Gets a script mark's run time on the run's clock, from its <c>marker name=&lt;name&gt; ms=</c> line (the first, as
    /// the script marks it once).
    /// </summary>
    /// <param name="name">The mark's name in the script.</param>
    /// <returns>The mark's milliseconds on the run's clock.</returns>
    /// <exception cref="InvalidOperationException">The run wrote no such mark.</exception>
    internal long MarkMilliseconds(string name) => Milliseconds(First("marker name=" + name + " "));

    /// <summary>
    /// Gets a script mark's movie seconds: its run time less the recording's movie origin's
    /// (<c>recording origin ... ms=</c>), both on the run's clock.
    /// </summary>
    /// <param name="name">The mark's name in the script.</param>
    /// <returns>The mark's seconds in the recording's movie.</returns>
    /// <exception cref="InvalidOperationException">The run wrote no such mark or no recording origin.</exception>
    internal double MarkMovieSeconds(string name) => (MarkMilliseconds(name) - Milliseconds(First("recording origin "))) / 1000.0;

    // A run-output line's run time on the run's clock: its ms field.
    private static long Milliseconds(string line) => long.Parse(Field(line, "ms"), CultureInfo.InvariantCulture);

    // Keeps a written line, and completes the waits it starts.
    private void Keep(string text)
    {
        List<TaskCompletionSource<string>> seen;
        lock (_gate)
        {
            _lines.Add(text);
            seen = [.. _waits.Where(item => text.StartsWith(item.Prefix, StringComparison.Ordinal)).Select(item => item.Seen)];
            _ = _waits.RemoveAll(item => text.StartsWith(item.Prefix, StringComparison.Ordinal));
        }

        foreach (TaskCompletionSource<string> wait in seen)
        {
            _ = wait.TrySetResult(text);
        }
    }

    /// <summary>The layer's console, with each line it writes kept.</summary>
    private sealed class TappedConsole(IConsole console, RunLines lines) : IConsole
    {
        public void Write(string text) => console.Write(text);

        public void WriteLine(string text)
        {
            console.WriteLine(text);
            lines.Keep(text);
        }

        public void ErrorWrite(string text) => console.ErrorWrite(text);

        public void ErrorWriteLine(string text) => console.ErrorWriteLine(text);

        public Task<string> ReadToEndAsync(CancellationToken ct) => console.ReadToEndAsync(ct);
    }
}
