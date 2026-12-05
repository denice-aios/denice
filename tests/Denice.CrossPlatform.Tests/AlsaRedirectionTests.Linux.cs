// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected ALSA playback handle, driven through what answers the snd_pcm_* replacements, in Chromium's measured order
/// (AlsaPcmOutputStream: open, set_params, prepare, avail_update, writei, delay, drop, close). The ALSA owner's replacements
/// only translate arguments; here a fake owner side hands out the handles, so libasound is never reached. Each test installs
/// the redirection on its own test layer, over a real loaded image whose slots are never written
/// (<see cref="ImagePatcherProbe"/>).
/// </summary>
public sealed class AlsaRedirectionTests
{
    private const int Signed16 = 2;
    private const int Float32 = 14;
    private const int Interleaved = 3;
    private const int Invalid = -22;
    private const int Again = -11;
    private readonly MixerCore _core = new();
    private readonly FakeAlsaHost _host = new();
    private readonly AlsaRedirection _redirection = new();
    private ImagePatcherProbe? _patcher;

    [Fact]
    public void PlaybackHandle_FollowsChromiumsSequence_AndItsSamplesReachTheMix()
    {
        using TestLayer t = Install();
        nint pcm = _redirection.OpenPlayback("default", 1);
        Assert.Equal(1, _redirection.OpenStreams);
        Assert.True(_redirection.Holds(pcm));
        Assert.Equal(AlsaPlaybackStream.Setup, _redirection.Control(pcm, "state"));

        Assert.Equal(0, SetParams(pcm, Float32, 2, MixerCore.SampleRate, 20_000));
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal(AlsaPlaybackStream.Prepared, _redirection.Control(pcm, "state"));
        Assert.Equal(960, _redirection.Available(pcm));
        Assert.True(_redirection.TryGetParams(pcm, out ulong buffer, out ulong period));
        Assert.Equal(960UL, buffer);
        Assert.Equal((ulong)AlsaPlaybackStream.PeriodFrames, period);
        WriteAndMix(pcm);
        RunControlCalls(pcm);

        Assert.Equal(0, _redirection.Close(pcm));
        Assert.Equal(0, _redirection.OpenStreams);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal([pcm], _host.Freed);
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackHandle_At44100HzSigned16Mono_IsConvertedToTheMixerRateOnBothChannels()
    {
        using TestLayer t = Install();
        nint pcm = _redirection.OpenPlayback("default", 1);
        Assert.Equal(0, SetParams(pcm, Signed16, 1, 44_100, 100_000));
        short[] frames = new short[4410];
        Array.Fill(frames, (short)-16384);

        Assert.Equal(2, _redirection.FrameBytes(pcm));
        Assert.Equal(4410, _redirection.Write(pcm, MemoryMarshal.AsBytes(frames.AsSpan()), 4410));

        float[] left = new float[480];
        float[] right = new float[480];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(-0.5f, left[200], 3);
        Assert.Equal(left[200], right[200]);
        Assert.Equal(0, _redirection.Close(pcm));
    }

    [Fact]
    public void UnsupportedParametersAndTheUnmeasuredHwSwPath_AreRefusedOnADeniceHandle()
    {
        using TestLayer t = Install();
        nint pcm = _redirection.OpenPlayback("default", 1);

        Assert.Equal(Invalid, SetParams(pcm, 10, 2, MixerCore.SampleRate, 20_000));
        Assert.Contains("format 10", _core.Failure, StringComparison.Ordinal);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal(Invalid, _redirection.Refuse(pcm, "snd_pcm_hw_params_any"));
        Assert.Equal(0, _redirection.Close(pcm));
    }

    [Fact]
    public void AHandleDeniceDidNotOpen_IsLeftToTheOriginalLibrary()
    {
        using TestLayer t = Install();
        const nint Capture = 0x4444;
        _redirection.CaptureOpened("hw:0", 0, 0, Capture);

        Assert.False(_redirection.Holds(Capture));
        Assert.Null(SetParams(Capture, Float32, 2, MixerCore.SampleRate, 20_000));
        Assert.Null(_redirection.Control(Capture, "prepare"));
        Assert.Null(_redirection.Close(Capture));
        Assert.Null(_redirection.Available(Capture));
        Assert.Null(_redirection.FrameBytes(Capture));
        Assert.Null(_redirection.Delay(Capture));
        Assert.Null(_redirection.Recover(Capture, -32));
        Assert.False(_redirection.TryGetParams(Capture, out _, out _));
        Assert.Equal(0, _redirection.OpenStreams);
    }

    [Fact]
    public void Replacements_AreTheOwnersAndOnlyThePatchedOriginalsAreRemembered()
    {
        using TestLayer t = Install();
        Assert.Same(_host.Installed, _redirection);
        Assert.Empty(_patcher!.ReplacedSlots);
        Assert.Throws<KeyNotFoundException>(() => _redirection.Original("snd_pcm_open"));
    }

    [Theory]
    [InlineData(2, 1, 1, 1, 0)]
    [InlineData(2, 3, 0, 48_000, 0)]
    [InlineData(2, 3, 9, 48_000, 0)]
    [InlineData(2, 3, 2, 0, 0)]
    [InlineData(14, 3, 8, 96_000, 5_000)]
    public void PlaybackStream_AcceptsOnlyInterleaved16BitOrFloatWithOneToEightChannels(int format, int access, uint channels, uint rate, uint latency)
    {
        using TestLayer t = Install();
        using var stream = new AlsaPlaybackStream("default");

        bool accepted = stream.Configure(format, access, channels, rate, latency);

        Assert.Equal(format == Float32 && channels == 8, accepted);
        Assert.Equal(accepted ? 2 * AlsaPlaybackStream.PeriodFrames : 0, stream.BufferFrames);
        Assert.Equal(0, stream.Write(ReadOnlySpan<byte>.Empty, 0));
    }

    // The test's layer: the fake owner side and mixer core, and the real image patcher wrapped so nothing is patched; then
    // the redirection is installed over this process's libSystem.Native.so, which imports no snd_pcm_* function.
    private TestLayer Install()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Use<IAlsaRedirectionHost>(_host);
        t.Use(_core);
        t.Wrap<IImagePatcher>(real => _patcher = new ImagePatcherProbe(real));
        _redirection.Install(ElfJumpSlots.Find("/libSystem.Native.so"));
        return t;
    }

    private int? SetParams(nint pcm, int format, uint channels, uint rate, uint latency) =>
        _redirection.SetParams(pcm, format, Interleaved, channels, rate, 1, latency);

    private void RunControlCalls(nint pcm)
    {
        Assert.Equal(0, _redirection.Control(pcm, "drain"));
        Assert.Equal(0, _redirection.Control(pcm, "drop"));
        Assert.Equal(AlsaPlaybackStream.Setup, _redirection.Control(pcm, "state"));
        Assert.Equal(AlsaPlaybackStream.PeriodFrames, _redirection.Delay(pcm));
        Assert.Equal(0, _redirection.Control(pcm, "prepare"));
        Assert.Equal(0, _redirection.Control(pcm, "start"));
        Assert.Equal(AlsaPlaybackStream.Running, _redirection.Control(pcm, "state"));
        Assert.Equal(0, _redirection.Control(pcm, "resume"));
        Assert.Equal(0, _redirection.Recover(pcm, -32));
        Assert.Equal(AlsaPlaybackStream.Prepared, _redirection.Control(pcm, "state"));
    }

    private void WriteAndMix(nint pcm)
    {
        float[] frames = new float[2 * 600];
        for (int frame = 0; frame < 600; frame++)
        {
            frames[2 * frame] = frame * 1e-3f;
            frames[(2 * frame) + 1] = -frame * 1e-3f;
        }

        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(frames.AsSpan());
        Assert.Equal(8, _redirection.FrameBytes(pcm));
        Assert.Equal(600, _redirection.Write(pcm, bytes, 600));
        Assert.Equal(AlsaPlaybackStream.Running, _redirection.Control(pcm, "state"));
        Assert.Equal(360, _redirection.Available(pcm));
        Assert.Equal(600 + AlsaPlaybackStream.PeriodFrames, _redirection.Delay(pcm));

        // A non-blocking device takes only the free frames, then nothing.
        Assert.Equal(360, _redirection.Write(pcm, bytes, 600));
        Assert.Equal(Again, _redirection.Write(pcm, bytes, 600));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.1f, left[100], 6);
        Assert.Equal(-0.1f, right[100], 6);
    }

    /// <summary>The ALSA owner's redirection side, with numbered handles.</summary>
    private sealed class FakeAlsaHost : IAlsaRedirectionHost
    {
        private nint _next = 0x1000;

        internal IAlsaRedirectionTarget? Installed { get; private set; }

        internal IReadOnlyDictionary<string, nint> Replacements { get; } = new Dictionary<string, nint>(StringComparer.Ordinal) { ["snd_pcm_open"] = 0x10 };

        internal List<nint> Freed { get; } = [];

        public IReadOnlyDictionary<string, nint> Redirect(IAlsaRedirectionTarget target)
        {
            Installed = target;
            return Replacements;
        }

        public nint NewHandle() => _next += 0x10;

        public void FreeHandle(nint handle) => Freed.Add(handle);
    }
}
