// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Proof only (DeniceAudioRedirectionProof): every call libcef.so makes through its redirected snd_pcm_* slots, recorded per
/// handle and run-length encoded, with DENICE's own handles marked. Normal builds do not compile it.
/// </summary>
internal static class AlsaCallLog
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<nint, StringBuilder> Sequences = [];
    private static readonly Dictionary<nint, string> LastCall = [];
    private static readonly Dictionary<nint, int> Repeats = [];
    private static readonly HashSet<nint> DeniceHandles = [];

    /// <summary>Gets each handle's call sequence; DENICE handles are marked "denice".</summary>
    internal static string Report
    {
        get
        {
            lock (Gate)
            {
                var text = new StringBuilder();
                foreach (KeyValuePair<nint, StringBuilder> pcm in Sequences)
                {
                    text.Append(DeniceHandles.Contains(pcm.Key) ? "denice pcm 0x" : "pcm 0x").Append(pcm.Key.ToString("x", CultureInfo.InvariantCulture)).Append(": ").Append(pcm.Value).Append(RunLength(pcm.Key)).Append('\n');
                }

                return text.ToString();
            }
        }
    }

    /// <summary>Marks a handle DENICE opened.</summary>
    /// <param name="pcm">The handle.</param>
    internal static void MarkDenice(nint pcm)
    {
        lock (Gate)
        {
            _ = DeniceHandles.Add(pcm);
        }
    }

    /// <summary>Records one call.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="call">The call.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    internal static void Note(nint pcm, string call, string? detail)
    {
        CrossPlatform.Browser.AudioProofLog.Count("alsa " + call);
        lock (Gate)
        {
            if (!Sequences.TryGetValue(pcm, out StringBuilder? sequence))
            {
                sequence = new StringBuilder();
                Sequences[pcm] = sequence;
            }

            if (detail is null && string.Equals(LastCall.GetValueOrDefault(pcm), call, StringComparison.Ordinal))
            {
                Repeats[pcm] = Repeats.GetValueOrDefault(pcm) + 1;
                return;
            }

            if (sequence.Length < 6000)
            {
                sequence.Append(RunLength(pcm)).Append(sequence.Length > 0 ? " " : string.Empty).Append(call);
                if (detail is not null)
                {
                    sequence.Append('(').Append(detail).Append(')');
                }
            }

            LastCall[pcm] = detail is null ? call : string.Empty;
            Repeats[pcm] = 1;
        }
    }

    private static string RunLength(nint pcm) => Repeats.TryGetValue(pcm, out int count) && count > 1 ? $"x{count}" : string.Empty;
}
