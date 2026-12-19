// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using Denice.Desktop.Audio;
using FluentAssertions;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The host's own sounds on every OS: read from a 16-bit stereo WAV at the mixer's rate with its cue, and mixed by the one
/// mixer core into the cycle its output plays and the same block the recording takes.
/// </summary>
public sealed class BootSoundTests
{
    private const int Frames = 256;

    [Fact]
    public void AWavIsReadAtItsSamplesWithItsCue()
    {
        HostSound sound = HostSound.Read(Wav([16384, -16384, 32767, 0, -32768, 8192], cue: 2));

        sound.Frames.Should().Be(3);
        sound.CueFrame.Should().Be(2);
        sound.LeadSeconds.Should().BeApproximately(2.0 / MixerCore.SampleRate, 1e-12);
        sound.Left.ToArray().Should().Equal(0.5f, 32767 / 32768f, -1f);
        sound.Right.ToArray().Should().Equal(-0.5f, 0f, 0.25f);
    }

    [Fact]
    public void AWavWithoutACueLinesUpOnItsFirstFrame()
    {
        HostSound sound = HostSound.Read(Wav([1, 2], cue: null));

        sound.CueFrame.Should().Be(0);
        sound.LeadSeconds.Should().Be(0);
    }

    [Fact]
    public void AnythingButAStereoSixteenBitWavAtTheMixersRateIsRefused()
    {
        byte[] mono = Wav([1, 2], cue: null);
        BinaryPrimitives.WriteUInt16LittleEndian(mono.AsSpan(22), 1);
        byte[] rate = Wav([1, 2], cue: null);
        BinaryPrimitives.WriteUInt32LittleEndian(rate.AsSpan(24), 44100);
        byte[] cueTooLate = Wav([1, 2], cue: 5);
        byte[] cut = Wav([1, 2, 3, 4], cue: null)[..^4];

        foreach (byte[] wav in new[] { mono, rate, cueTooLate, cut, "RIFF0000WAVX"u8.ToArray(), [] })
        {
            Action read = () => HostSound.Read(wav);
            read.Should().Throw<InvalidDataException>();
        }
    }

    [Fact]
    public void TheMixerAddsAHostSoundToTheCycleAndTheBlockTheRecordingTakes()
    {
        var core = new MixerCore();
        HostSound sound = HostSound.Read(Wav(Enumerable.Repeat((short)8192, Frames * 2 * 3 / 2).ToArray(), cue: null));
        core.PlaySound(sound, 1_000_000);
        float[] left = new float[Frames];
        float[] right = new float[Frames];

        core.RenderCycle(left, right, 1_000_000);
        var log = new SinkLog();
        core.DrainTo(LoggingSink.Create(log));
        core.RenderCycle(left, right, 2_000_000);

        log.Packets.Should().ContainSingle("the first cycle carried the sound into the recording's block");
        log.Packets[0].Should().Equal(Enumerable.Repeat(0.25f, Frames));
        log.RightPackets[0].Should().Equal(Enumerable.Repeat(0.25f, Frames));
        left.Should().Equal(Enumerable.Repeat(0.25f, Frames / 2).Concat(new float[Frames / 2]), "the sound plays on to its end in the next cycle, which is silent after it");
        core.HostSoundFramesMixed.Should().Be(sound.Frames);
    }

    [Fact]
    public void QueuedHostSoundsPlayOneAfterAnother()
    {
        var core = new MixerCore();
        core.PlaySound(HostSound.Read(Wav([8192, 8192], cue: null)), 0);
        core.PlaySound(HostSound.Read(Wav([16384, 16384], cue: null)), 0);
        float[] left = new float[4];
        float[] right = new float[4];

        core.RenderCycle(left, right, 0);

        left.Should().Equal(0.25f, 0.5f, 0f, 0f);
        right.Should().Equal(0.25f, 0.5f, 0f, 0f);
        Action none = () => core.PlaySound(null!, 0);
        none.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void HostSoundsArePlayedOnlyOnceEveryQueuedFrameIsMixed()
    {
        var core = new MixerCore();
        core.HostSoundsPlayed.Should().BeTrue("nothing is queued");
        core.PlaySound(HostSound.Read(Wav([8192, 8192, 16384, 16384], cue: null)), 0);
        core.HostSoundsPlayed.Should().BeFalse("its two frames are queued and none is mixed");

        core.RenderCycle(new float[1], new float[1], 0);
        core.HostSoundsPlayed.Should().BeFalse("one of its two frames is mixed");

        core.RenderCycle(new float[1], new float[1], 0);
        core.HostSoundsPlayed.Should().BeTrue("both frames are mixed");
    }

    [Fact]
    public void AHostSoundStartsAtTheSampleOfItsPlannedMomentInWhicheverCycleHoldsIt()
    {
        var core = new MixerCore();
        const long cycleStart = 5_000_000_000;
        const int planned = 300;
        core.PlaySound(HostSound.Read(Wav([8192, 8192, 16384, 16384], cue: null)), cycleStart + (planned * 1_000_000_000L / MixerCore.SampleRate));
        float[] left = new float[Frames];
        float[] right = new float[Frames];

        core.RenderCycle(left, right, cycleStart);
        core.HostSoundFramesMixed.Should().Be(0, "the cycle ends before the planned moment");
        left.Should().OnlyContain(sample => sample == 0);

        core.RenderCycle(left, right, cycleStart + (Frames * 1_000_000_000L / MixerCore.SampleRate));

        int at = planned - Frames;
        left.Should().Equal(new float[at].Concat([0.25f, 0.5f]).Concat(new float[Frames - at - 2]), "the sound starts at its planned sample of the cycle that holds it");
        right.Should().Equal(left);
        core.HostSoundFramesMixed.Should().Be(2);
        core.HostSoundsPlayed.Should().BeTrue();
    }

    [Fact]
    public void AHostSoundWhoseMomentHasPassedStartsWholeAtTheNextCycle()
    {
        var core = new MixerCore();
        core.PlaySound(HostSound.Read(Wav([8192, 8192, 16384, 16384], cue: null)), 1_000_000);
        float[] left = new float[4];
        float[] right = new float[4];

        core.RenderCycle(left, right, 2_000_000);

        left.Should().Equal(0.25f, 0.5f, 0f, 0f);
    }

    [Fact]
    public void AHostSoundPlannedDuringTheOneBeforeItStartsWhenThatOneEnds()
    {
        var core = new MixerCore();
        core.PlaySound(HostSound.Read(Wav([8192, 8192, 8192, 8192, 8192, 8192], cue: null)), 0);
        core.PlaySound(HostSound.Read(Wav([16384, 16384], cue: null)), 1_000_000_000L / MixerCore.SampleRate);
        float[] left = new float[5];
        float[] right = new float[5];

        core.RenderCycle(left, right, 0);

        left.Should().Equal([0.25f, 0.25f, 0.25f, 0.5f, 0f], "queued sounds still play one after another, never over each other");
    }

    /// <summary>A 16-bit stereo WAV at the mixer's rate: samples interleaved left, right; an optional cue point.</summary>
    internal static byte[] Wav(short[] samples, int? cue)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(MixerCore.SampleRate);
        writer.Write(MixerCore.SampleRate * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        if (cue is { } frame)
        {
            writer.Write("cue "u8);
            writer.Write(28);
            writer.Write(1);
            writer.Write(1);
            writer.Write(frame);
            writer.Write("data"u8);
            writer.Write(0);
            writer.Write(0);
            writer.Write(frame);
        }

        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (short sample in samples)
        {
            writer.Write(sample);
        }

        writer.Flush();
        byte[] wav = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        return wav;
    }
}
