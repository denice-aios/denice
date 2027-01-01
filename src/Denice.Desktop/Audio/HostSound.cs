// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using Denice.Desktop.Boot;

namespace Denice.Desktop.Audio;

/// <summary>
/// A sound the host itself plays into the mixer, so it reaches the speakers and the recording together: two channels at
/// the mixer's rate, read once from an embedded 16-bit PCM WAV, with the cue point that marks the moment it lines up with
/// (the Inviting sound's cue is the jitter, after its surge's lead).
/// </summary>
internal sealed class HostSound
{
    private readonly float[] _left;
    private readonly float[] _right;

    private HostSound(float[] left, float[] right, int cueFrame)
    {
        _left = left;
        _right = right;
        CueFrame = cueFrame;
    }

    /// <summary>
    /// Gets the boot show's Inviting sound: the jitter and the opening, read once. It is kept apart from this type
    /// (<see cref="EmbeddedSounds"/>), so the mixer's real-time render, which reads sounds, runs no static initialization.
    /// </summary>
    internal static HostSound Inviting => EmbeddedSounds.InvitingSound.Value;

    /// <summary>Gets the sound's length in frames at the mixer's rate.</summary>
    internal int Frames => _left.Length;

    /// <summary>Gets the frame the sound lines up on.</summary>
    internal int CueFrame { get; }

    /// <summary>Gets how long the sound plays before its cue.</summary>
    internal double LeadSeconds => CueFrame / (double)MixerCore.SampleRate;

    /// <summary>Gets the left channel.</summary>
    internal ReadOnlySpan<float> Left => _left;

    /// <summary>Gets the left channel before the cue: the lead, which the page plays.</summary>
    internal ReadOnlySpan<float> LeadLeft => _left.AsSpan(0, CueFrame);

    /// <summary>Gets the right channel before the cue.</summary>
    internal ReadOnlySpan<float> LeadRight => _right.AsSpan(0, CueFrame);

    /// <summary>Gets the right channel.</summary>
    internal ReadOnlySpan<float> Right => _right;

    /// <summary>
    /// Reads a WAV: RIFF/WAVE, 16-bit PCM, two channels at the mixer's rate, with at most one cue point (none means the
    /// sound lines up on its first frame).
    /// </summary>
    /// <param name="wav">The file's bytes.</param>
    /// <returns>The sound.</returns>
    /// <exception cref="InvalidDataException">The file is not such a WAV.</exception>
    internal static HostSound Read(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12 || !Tag(wav, 0, "RIFF"u8) || !Tag(wav, 8, "WAVE"u8))
        {
            throw new InvalidDataException("A host sound must be a RIFF WAVE file.");
        }

        bool format = false;
        int cue = 0;
        ReadOnlySpan<byte> data = default;
        bool hasData = false;
        int offset = 12;
        while (offset + 8 <= wav.Length)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(wav[(offset + 4)..]));
            if (size > wav.Length - offset - 8)
            {
                throw new InvalidDataException("A host sound's chunk runs past the end of the file.");
            }

            ReadOnlySpan<byte> chunk = wav.Slice(offset + 8, size);
            if (Tag(wav, offset, "fmt "u8))
            {
                format = IsMixerFormat(chunk);
            }
            else if (Tag(wav, offset, "cue "u8))
            {
                cue = ReadCue(chunk);
            }
            else if (Tag(wav, offset, "data"u8))
            {
                data = chunk;
                hasData = true;
            }

            // Chunks are padded to an even size.
            offset += 8 + size + (size & 1);
        }

        if (!format || !hasData || data.Length % 4 != 0)
        {
            throw new InvalidDataException($"A host sound must be 16-bit PCM, two channels at {MixerCore.SampleRate} Hz, with whole frames of data.");
        }

        int frames = data.Length / 4;
        if (cue > frames)
        {
            throw new InvalidDataException("A host sound's cue lies past its end.");
        }

        var left = new float[frames];
        var right = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            left[frame] = BinaryPrimitives.ReadInt16LittleEndian(data[(frame * 4)..]) / 32768f;
            right[frame] = BinaryPrimitives.ReadInt16LittleEndian(data[((frame * 4) + 2)..]) / 32768f;
        }

        return new HostSound(left, right, cue);
    }

    /// <summary>Gets the sound from its cue on, lining up on its first frame: the hit, the only part the host plays.</summary>
    /// <returns>The hit.</returns>
    internal HostSound FromCue() => new(_left[CueFrame..], _right[CueFrame..], 0);

    private static bool Tag(ReadOnlySpan<byte> bytes, int offset, ReadOnlySpan<byte> tag) =>
        offset + 4 <= bytes.Length && bytes.Slice(offset, 4).SequenceEqual(tag);

    private static bool IsMixerFormat(ReadOnlySpan<byte> format) =>
        format.Length >= 16
        && BinaryPrimitives.ReadUInt16LittleEndian(format) == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) == 2
        && BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) == MixerCore.SampleRate
        && BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) == 16;

    private static int ReadCue(ReadOnlySpan<byte> cue)
    {
        // One cue point: its count, then id, position, chunk id, chunk start, block start and the sample offset.
        if (cue.Length < 4 + 24 || BinaryPrimitives.ReadUInt32LittleEndian(cue) != 1)
        {
            throw new InvalidDataException("A host sound carries at most one cue point.");
        }

        return checked((int)BinaryPrimitives.ReadUInt32LittleEndian(cue[(4 + 20)..]));
    }

    // The embedded sounds, read once on first use.
    private static class EmbeddedSounds
    {
        internal static readonly Lazy<HostSound> InvitingSound = new(() => Read(BootAssets.Read(BootAssets.InvitingSound)));
    }
}
