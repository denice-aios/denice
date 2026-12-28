// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser-audio redirection's trace seam (<see cref="IAudioTrace"/>): with the product's probe, which traces nothing,
/// nothing is formatted; a registered probe receives every event, counter and handle call, formatted with the invariant
/// culture. Each test registers its probe on its own layer.
/// </summary>
public sealed class AudioTraceTests
{
    [Fact]
    public void WithNoProbeAMessageIsNeverFormatted()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<IRedirectionProbe>(new NoRedirectionProbe()).Shared<IAudioTrace>(_ => new AudioTrace());
        var hole = new CountingHole();

        ServiceLookup.Get<IAudioTrace>().Note($"event {hole}");
        ServiceLookup.Get<IAudioTrace>().Count($"counter {hole}");
        ServiceLookup.Get<IAudioTrace>().RecordCall(new FakeStream(1), "call", $"detail {hole}");

        Assert.False(ServiceLookup.Get<IAudioTrace>().IsOn);
        Assert.Equal(0, hole.Formatted);
    }

    [Fact]
    public void AnInstalledProbeReceivesEveryKindOfReport()
    {
        var probe = new RecordingProbe();
        using (TestLookup.Begin(Unfaked.Fail).Use<IRedirectionProbe>(probe).Shared<IAudioTrace>(_ => new AudioTrace()))
        {
            ServiceLookup.Get<IAudioTrace>().Note("plain event 7a1");
            ServiceLookup.Get<IAudioTrace>().Note($"formatted event {1.5:F1} 7a1");
            ServiceLookup.Get<IAudioTrace>().Count("plain counter 7a1");
            ServiceLookup.Get<IAudioTrace>().Count($"formatted counter {0x2a:x} 7a1", 3);
            ServiceLookup.Get<IAudioTrace>().RecordCall(new FakeStream(0x7a1), "writei");
            ServiceLookup.Get<IAudioTrace>().RecordCall(new FakeStream(0x7a1), "open", $"device {2} 7a1");
            ServiceLookup.Get<IAudioTrace>().OwnHandle(new FakeStream(0x7a1));

            Assert.True(ServiceLookup.Get<IAudioTrace>().IsOn);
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

        public void RecordCall(Handle stream, string name, string? detail) => Add($"call {Pointer(stream)} {name} {detail}");

        public void OwnHandle(Handle stream) => Add($"own {Pointer(stream)}");

        private static nint Pointer(Handle stream) => stream.TryValue(out nint pointer) ? pointer : 0;

        private void Add(string entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }
    }
}
