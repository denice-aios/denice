// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The call log of the browser-audio redirection proofs (Category=Proof): ordered events,
/// named counters, and every call made on each native stream handle (libcef.so's redirected snd_pcm_* calls on Linux),
/// run-length encoded with DENICE's own handles marked. The proof registers one log as the redirection's trace probe on its
/// process-wide test layer (<see cref="Install"/>), which the native audio threads also see; <see cref="Installed"/> returns the
/// registered one. It is never written from the mixer's real-time thread. It is test code: the proof tests install it, and nothing in the product refers to it.
/// </summary>
internal sealed class AudioProofLog : IRedirectionProbe
{
    private const int MaximumLines = 20000;
    private const int MaximumSequence = 6000;
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];
    private readonly SortedDictionary<string, long> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<Handle, StringBuilder> _sequences = [];
    private readonly Dictionary<Handle, string> _lastCall = [];
    private readonly Dictionary<Handle, int> _repeats = [];
    private readonly HashSet<Handle> _ownHandles = [];

    private AudioProofLog()
    {
    }

    /// <summary>Gets the events in order, one per line.</summary>
    internal string Events
    {
        get
        {
            lock (_gate)
            {
                return string.Join('\n', _lines);
            }
        }
    }

    /// <summary>Gets every counter as name=value lines.</summary>
    internal string CounterReport
    {
        get
        {
            lock (_gate)
            {
                var text = new StringBuilder();
                foreach (KeyValuePair<string, long> counter in _counters)
                {
                    text.Append(counter.Key).Append('=').Append(counter.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }

                return text.ToString();
            }
        }
    }

    /// <summary>Gets each handle's call sequence; DENICE's own handles are marked "denice".</summary>
    internal string HandleReport
    {
        get
        {
            lock (_gate)
            {
                var text = new StringBuilder();
                foreach (KeyValuePair<Handle, StringBuilder> handle in _sequences)
                {
                    text.Append(_ownHandles.Contains(handle.Key) ? "denice pcm 0x" : "pcm 0x").Append(Hex(handle.Key)).Append(": ").Append(handle.Value).Append(RunLength(handle.Key)).Append('\n');
                }

                return text.ToString();
            }
        }
    }

    /// <inheritdoc />
    public void Note(string text)
    {
        lock (_gate)
        {
            if (_lines.Count < MaximumLines)
            {
                _lines.Add(text);
            }
        }
    }

    /// <inheritdoc />
    public void Count(string name, long amount)
    {
        lock (_gate)
        {
            _counters[name] = _counters.GetValueOrDefault(name) + amount;
        }
    }

    /// <inheritdoc />
    public void RecordCall(Handle stream, string name, string? detail)
    {
        Count("alsa " + name, 1);
        lock (_gate)
        {
            if (!_sequences.TryGetValue(stream, out StringBuilder? sequence))
            {
                sequence = new StringBuilder();
                _sequences[stream] = sequence;
            }

            if (detail is null && string.Equals(_lastCall.GetValueOrDefault(stream), name, StringComparison.Ordinal))
            {
                _repeats[stream] = _repeats.GetValueOrDefault(stream) + 1;
                return;
            }

            if (sequence.Length < MaximumSequence)
            {
                sequence.Append(RunLength(stream)).Append(sequence.Length > 0 ? " " : string.Empty).Append(name);
                if (detail is not null)
                {
                    sequence.Append('(').Append(detail).Append(')');
                }
            }

            _lastCall[stream] = detail is null ? name : string.Empty;
            _repeats[stream] = 1;
        }
    }

    /// <inheritdoc />
    public void OwnHandle(Handle stream)
    {
        lock (_gate)
        {
            _ = _ownHandles.Add(stream);
        }
    }

    /// <summary>
    /// Installs a new log as the redirection's trace probe on the proof's layer, before the proof creates its browser. The
    /// layer is the process-wide one (<c>TestLookup.BeginForProcess</c>), so the native audio threads trace into it too.
    /// </summary>
    /// <param name="layer">The proof's layer.</param>
    internal static void Install(TestLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        _ = layer.Use<IRedirectionProbe>(new AudioProofLog());
    }

    /// <summary>Gets the proof's call log: the trace probe registered on the proof's layer by <see cref="Install"/>.</summary>
    /// <returns>The installed log.</returns>
    internal static AudioProofLog Installed() =>
        ServiceLookup.Get<IRedirectionProbe>() as AudioProofLog ?? throw new InvalidOperationException("The proof's call log is not installed.");

    /// <summary>Reads a named counter.</summary>
    /// <param name="name">The counter.</param>
    /// <returns>Its value, or zero.</returns>
    internal long Counter(string name)
    {
        lock (_gate)
        {
            return _counters.GetValueOrDefault(name);
        }
    }

    // The stream pointer in hex, read back from the OS handle the redirection made.
    private static string Hex(Handle handle) =>
        handle.TryValue(out nint pcm) ? pcm.ToString("x", CultureInfo.InvariantCulture) : handle.ToString();

    private string RunLength(Handle handle) => _repeats.TryGetValue(handle, out int count) && count > 1 ? $"x{count}" : string.Empty;
}
