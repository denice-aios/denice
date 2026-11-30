// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser-audio redirection's trace seam (<see cref="AudioTrace"/>): with no probe installed nothing is formatted;
/// an installed probe receives every event, counter and handle call, formatted with the invariant culture. The trace is
/// process-wide and other tests' redirection code may report into it meanwhile, so each test looks for its own entries.
/// </summary>
[Collection(Collection)]
public sealed class AudioTraceTests
{
    /// <summary>The tests that install a process-wide trace probe run one at a time.</summary>
    internal const string Collection = "Process-wide audio trace";

    [Fact]
    public void WithNoProbeAMessageIsNeverFormatted()
    {
        var hole = new CountingHole();
        AudioTrace.Use(null);

        AudioTrace.Note($"event {hole}");
        AudioTrace.Count($"counter {hole}");
        AudioTrace.Call(1, "call", $"detail {hole}");

        Assert.False(AudioTrace.IsOn);
        Assert.Equal(0, hole.Formatted);
    }

    [Fact]
    public void AnInstalledProbeReceivesEveryKindOfReport()
    {
        var probe = new RecordingProbe();
        AudioTrace.Use(probe);
        try
        {
            AudioTrace.Note("plain event 7a1");
            AudioTrace.Note($"formatted event {1.5:F1} 7a1");
            AudioTrace.Count("plain counter 7a1");
            AudioTrace.Count($"formatted counter {0x2a:x} 7a1", 3);
            AudioTrace.Call(0x7a1, "writei");
            AudioTrace.Call(0x7a1, "open", $"device {2} 7a1");
            AudioTrace.OwnHandle(0x7a1);

            Assert.True(AudioTrace.IsOn);
        }
        finally
        {
            AudioTrace.Use(null);
        }

        Assert.Contains("plain event 7a1", probe.Entries);
        Assert.Contains("formatted event 1.5 7a1", probe.Entries);
        Assert.Contains("count plain counter 7a1 1", probe.Entries);
        Assert.Contains("count formatted counter 2a 7a1 3", probe.Entries);
        Assert.Contains("call 1953 writei ", probe.Entries);
        Assert.Contains("call 1953 open device 2 7a1", probe.Entries);
        Assert.Contains("own 1953", probe.Entries);
    }

    private sealed class CountingHole
    {
        internal int Formatted { get; private set; }

        public override string ToString()
        {
            Formatted++;
            return "hole";
        }
    }

    private sealed class RecordingProbe : IRedirectionProbe
    {
        private readonly Lock _gate = new();
        private readonly List<string> _entries = [];

        internal IReadOnlyList<string> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public void Note(string text) => Add(text);

        public void Count(string name, long amount) => Add($"count {name} {amount}");

        public void Call(nint handle, string call, string? detail) => Add($"call {handle} {call} {detail}");

        public void OwnHandle(nint handle) => Add($"own {handle}");

        private void Add(string entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }
    }
}
