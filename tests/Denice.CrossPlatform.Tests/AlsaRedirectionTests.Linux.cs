// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected ALSA playback handle, driven through the snd_pcm_* replacements in Chromium's measured order
/// (AlsaPcmOutputStream: open, set_params, prepare, avail_update, writei, delay, drop, close). Every call is on a DENICE
/// handle, so libasound is never reached.
/// </summary>
[Collection(LinuxAudioRedirectionCollection.Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Calls the replacements libcef.so receives, with unmanaged ALSA handles and buffers.")]
public sealed unsafe class AlsaRedirectionTests
{
    private const int Signed16 = 2;
    private const int Float32 = 14;
    private const int Interleaved = 3;
    private const int Invalid = -22;
    private const int Again = -11;
    private readonly MixerCore _core = new();

    /// <summary>Initializes a new instance of the <see cref="AlsaRedirectionTests"/> class.</summary>
    public AlsaRedirectionTests() => AlsaRedirection.UseMixer(_core);

    [Fact]
    public void PlaybackHandle_FollowsChromiumsSequence_AndItsSamplesReachTheMix()
    {
        nint pcm = Open();
        Assert.Equal(1, AlsaRedirection.OpenStreams);
        Assert.Equal(AlsaPlaybackStream.Setup, Call("snd_pcm_state", pcm));

        Assert.Equal(0, SetParams(pcm, Float32, 2, MixerCore.SampleRate, 20_000));
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal(AlsaPlaybackStream.Prepared, Call("snd_pcm_state", pcm));
        Assert.Equal(960, Available(pcm));
        ulong buffer;
        ulong period;
        Assert.Equal(0, ((delegate* unmanaged<nint, ulong*, ulong*, int>)Replacement("snd_pcm_get_params"))(pcm, &buffer, &period));
        Assert.Equal(960UL, buffer);
        Assert.Equal((ulong)AlsaPlaybackStream.PeriodFrames, period);
        Assert.Equal("default", ElfImage.Text((nint)((delegate* unmanaged<nint, byte*>)Replacement("snd_pcm_name"))(pcm)));
        WriteAndMix(pcm);
        RunControlCalls(pcm);

        Assert.Equal(0, Call("snd_pcm_close", pcm));
        Assert.Equal(0, AlsaRedirection.OpenStreams);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackHandle_At44100HzSigned16Mono_IsConvertedToTheMixerRateOnBothChannels()
    {
        nint pcm = Open();
        Assert.Equal(0, SetParams(pcm, Signed16, 1, 44_100, 100_000));
        short* frames = stackalloc short[4410];
        new Span<short>(frames, 4410).Fill(-16384);

        Assert.Equal(4410, Write(pcm, (nint)frames, 4410));

        float[] left = new float[480];
        float[] right = new float[480];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(-0.5f, left[200], 3);
        Assert.Equal(left[200], right[200]);
        Assert.Equal(0, Call("snd_pcm_close", pcm));
    }

    [Fact]
    public void UnsupportedParametersAndTheUnmeasuredHwSwPath_AreRefusedOnADeniceHandle()
    {
        nint pcm = Open();

        Assert.Equal(Invalid, SetParams(pcm, 10, 2, MixerCore.SampleRate, 20_000));
        Assert.Contains("format 10", _core.Failure, StringComparison.Ordinal);
        Assert.Equal(0, _core.RegisteredSources);

        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, int>)Replacement("snd_pcm_hw_params_any"))(pcm, 0));
        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, int>)Replacement("snd_pcm_hw_params"))(pcm, 0));
        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, int>)Replacement("snd_pcm_sw_params_current"))(pcm, 0));
        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, int>)Replacement("snd_pcm_sw_params"))(pcm, 0));
        foreach (string name in new[] { "snd_pcm_hw_params_set_access", "snd_pcm_hw_params_set_format", "snd_pcm_hw_params_set_channels", "snd_pcm_hw_params_set_rate_resample", "snd_pcm_hw_params_test_format", "snd_pcm_hw_params_set_buffer_size_near", "snd_pcm_sw_params_set_avail_min", "snd_pcm_sw_params_set_start_threshold" })
        {
            Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, nint, int>)Replacement(name))(pcm, 0, 0));
        }

        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, nint, nint, int>)Replacement("snd_pcm_hw_params_set_rate_near"))(pcm, 0, 0, 0));
        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, nint, nint, int>)Replacement("snd_pcm_hw_params_set_period_size_near"))(pcm, 0, 0, 0));
        Assert.Equal(Invalid, ((delegate* unmanaged<nint, nint, ulong, long>)Replacement("snd_pcm_readi"))(pcm, 0, 1));
        Assert.Equal(0, Call("snd_pcm_close", pcm));
    }

    [Fact]
    public void Replacements_CoverChromiumsPlaybackPathAndTheParameterCallsTheyRefuse()
    {
        Assert.Equal(30, AlsaRedirection.Replacements.Count);
        Assert.All(AlsaRedirection.Replacements, pair => Assert.StartsWith("snd_pcm_", pair.Key, StringComparison.Ordinal));
        Assert.All(AlsaRedirection.Replacements.Values, function => Assert.NotEqual(0, function));
    }

    [Theory]
    [InlineData(2, 1, 1, 1, 0)]
    [InlineData(2, 3, 0, 48_000, 0)]
    [InlineData(2, 3, 9, 48_000, 0)]
    [InlineData(2, 3, 2, 0, 0)]
    [InlineData(14, 3, 8, 96_000, 5_000)]
    public void PlaybackStream_AcceptsOnlyInterleaved16BitOrFloatWithOneToEightChannels(int format, int access, uint channels, uint rate, uint latency)
    {
        using var stream = new AlsaPlaybackStream("default");

        bool accepted = stream.Configure(format, access, channels, rate, latency);

        Assert.Equal(format == Float32 && channels == 8, accepted);
        Assert.Equal(accepted ? 2 * AlsaPlaybackStream.PeriodFrames : 0, stream.BufferFrames);
        Assert.Equal(0, stream.Write(0, 0));
    }

    private static void RunControlCalls(nint pcm)
    {
        Assert.Equal(0, Call("snd_pcm_drain", pcm));
        Assert.Equal(0, Call("snd_pcm_drop", pcm));
        Assert.Equal(AlsaPlaybackStream.Setup, Call("snd_pcm_state", pcm));
        Assert.Equal(AlsaPlaybackStream.PeriodFrames, Delay(pcm));
        Assert.Equal(0, Call("snd_pcm_prepare", pcm));
        Assert.Equal(0, Call("snd_pcm_start", pcm));
        Assert.Equal(AlsaPlaybackStream.Running, Call("snd_pcm_state", pcm));
        Assert.Equal(0, Call("snd_pcm_resume", pcm));
        Assert.Equal(0, ((delegate* unmanaged<nint, int, int, int>)Replacement("snd_pcm_recover"))(pcm, -32, 1));
        Assert.Equal(AlsaPlaybackStream.Prepared, Call("snd_pcm_state", pcm));
    }

    private static nint Replacement(string name) => AlsaRedirection.Replacements[name];

    private static int Call(string name, nint pcm) => ((delegate* unmanaged<nint, int>)Replacement(name))(pcm);

    private static nint Open()
    {
        nint pcm;
        byte* name = stackalloc byte[] { (byte)'d', (byte)'e', (byte)'f', (byte)'a', (byte)'u', (byte)'l', (byte)'t', 0 };
        Assert.Equal(0, ((delegate* unmanaged<nint*, byte*, int, int, int>)Replacement("snd_pcm_open"))(&pcm, name, 0, 1));
        Assert.NotEqual(0, pcm);
        return pcm;
    }

    private static int SetParams(nint pcm, int format, uint channels, uint rate, uint latency) =>
        ((delegate* unmanaged<nint, int, int, uint, uint, int, uint, int>)Replacement("snd_pcm_set_params"))(pcm, format, Interleaved, channels, rate, 1, latency);

    private static long Available(nint pcm) => ((delegate* unmanaged<nint, long>)Replacement("snd_pcm_avail_update"))(pcm);

    private static long Write(nint pcm, nint frames, ulong count) => ((delegate* unmanaged<nint, nint, ulong, long>)Replacement("snd_pcm_writei"))(pcm, frames, count);

    private static long Delay(nint pcm)
    {
        long delay;
        Assert.Equal(0, ((delegate* unmanaged<nint, long*, int>)Replacement("snd_pcm_delay"))(pcm, &delay));
        return delay;
    }

    private void WriteAndMix(nint pcm)
    {
        float* frames = stackalloc float[2 * 600];
        for (int frame = 0; frame < 600; frame++)
        {
            frames[2 * frame] = frame * 1e-3f;
            frames[(2 * frame) + 1] = -frame * 1e-3f;
        }

        Assert.Equal(600, Write(pcm, (nint)frames, 600));
        Assert.Equal(AlsaPlaybackStream.Running, Call("snd_pcm_state", pcm));
        Assert.Equal(360, Available(pcm));
        Assert.Equal(600 + AlsaPlaybackStream.PeriodFrames, Delay(pcm));

        // A non-blocking device takes only the free frames, then nothing.
        Assert.Equal(360, Write(pcm, (nint)frames, 600));
        Assert.Equal(Again, Write(pcm, (nint)frames, 600));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.1f, left[100], 6);
        Assert.Equal(-0.1f, right[100], 6);
    }
}
