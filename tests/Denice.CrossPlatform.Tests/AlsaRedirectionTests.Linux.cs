// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected ALSA playback pcm, driven through the redirection's bookkeeping (<see cref="AlsaEngineRedirection"/>) that
/// the snd_pcm_* replacements ask, in Chromium's measured order (AlsaPcmOutputStream: open, set_params, prepare,
/// avail_update, writei, delay, drop, close), with the Linux library's <see cref="AlsaRedirection"/> answering. The ALSA
/// owner's replacements only translate arguments and hand out the fake pcm memory; here the test numbers the pcms and
/// gives the sample widths, so libasound is never reached. The patching itself runs over a real loaded image whose slots
/// are never written (<see cref="ImagePatcherProbe"/>).
/// </summary>
public sealed class AlsaRedirectionTests
{
    private const int Signed16 = 2;
    private const int Float32 = 14;
    private const int Interleaved = 3;
    private const int Invalid = -22;
    private const int Again = -11;
    private readonly MixerCore _core = new();
    private readonly AlsaRedirection _redirection = new();
    private readonly AlsaEngineRedirection _engine;
    private ImagePatcherProbe? _patcher;
    private nint _nextPcm = 0x1000;

    /// <summary>Initializes a new instance of the <see cref="AlsaRedirectionTests"/> class with a fresh redirection.</summary>
    public AlsaRedirectionTests()
    {
        // libasound's physical widths of the two formats Chromium uses; any other is invalid.
        _engine = new AlsaEngineRedirection(_redirection, format => format switch { Signed16 => 16, Float32 => 32, _ => Invalid });
    }

    [Fact]
    public void PlaybackHandle_FollowsChromiumsSequence_AndItsSamplesReachTheMix()
    {
        using TestLayer t = Install();
        nint pcm = OpenPlayback();
        Assert.Equal(1, _redirection.OpenStreams);
        Assert.True(_engine.Holds(pcm));
        Assert.Equal(AlsaPlaybackStream.Setup, _engine.Control(pcm, "state"));

        Assert.Equal(0, SetParams(pcm, Float32, 2, MixerCore.SampleRate, 20_000));
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal(AlsaPlaybackStream.Prepared, _engine.Control(pcm, "state"));
        Assert.Equal(960, _engine.Available(pcm));
        Assert.True(_engine.TryGetParams(pcm, out ulong buffer, out ulong period));
        Assert.Equal(960UL, buffer);
        Assert.Equal((ulong)AlsaPlaybackStream.PeriodFrames, period);
        WriteAndMix(pcm);
        RunControlCalls(pcm);

        Assert.Equal(0, _engine.Close(pcm));
        Assert.Equal(0, _redirection.OpenStreams);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.False(_engine.Holds(pcm), "a closed pcm is forgotten, so the owner frees its memory");
        Assert.Null(_engine.Control(pcm, "state"));
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackHandle_At44100HzSigned16Mono_IsConvertedToTheMixerRateOnBothChannels()
    {
        using TestLayer t = Install();
        nint pcm = OpenPlayback();
        Assert.Equal(0, _engine.FrameBytes(pcm));
        Assert.Equal(0, SetParams(pcm, Signed16, 1, 44_100, 100_000));
        short[] frames = new short[4410];
        Array.Fill(frames, (short)-16384);

        Assert.Equal(2, _engine.FrameBytes(pcm));
        Assert.Equal(4410, _engine.Write(pcm, MemoryMarshal.AsBytes(frames.AsSpan()), 4410));

        float[] left = new float[480];
        float[] right = new float[480];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(-0.5f, left[200], 3);
        Assert.Equal(left[200], right[200]);
        Assert.Equal(0, _engine.Close(pcm));
    }

    [Fact]
    public void UnsupportedParametersAndTheUnmeasuredHwSwPath_AreRefusedOnADeniceHandle()
    {
        using TestLayer t = Install();
        nint pcm = OpenPlayback();

        Assert.Equal(Invalid, SetParams(pcm, 10, 2, MixerCore.SampleRate, 20_000));
        Assert.Contains("format 10", _core.Failure, StringComparison.Ordinal);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal(0, _engine.FrameBytes(pcm));
        Assert.Equal(Invalid, _engine.Refuse(pcm, "snd_pcm_hw_params_any"));
        Assert.Equal(0, _engine.Close(pcm));
    }

    [Fact]
    public void AHandleDeniceDidNotOpen_IsLeftToTheOriginalLibrary()
    {
        using TestLayer t = Install();
        const nint Capture = 0x4444;
        const nint NeverOpened = 0x5555;
        _engine.CaptureOpened("hw:0", 0, 0, Capture);

        foreach (nint pcm in (nint[])[Capture, NeverOpened])
        {
            Assert.False(_engine.Holds(pcm));
            Assert.Null(SetParams(pcm, Float32, 2, MixerCore.SampleRate, 20_000));
            Assert.Null(_engine.Control(pcm, "prepare"));
            Assert.Null(_engine.Available(pcm));
            Assert.Null(_engine.FrameBytes(pcm));
            Assert.Null(_engine.Delay(pcm));
            Assert.Null(_engine.Recover(pcm, -32));
            Assert.False(_engine.TryGetParams(pcm, out _, out _));
            Assert.Null(_engine.Close(pcm));
        }

        Assert.Equal(0, _redirection.OpenStreams);
    }

    [Fact]
    public void APlaybackPcmTheTargetFailsToTake_IsForgottenAgain_SoTheOwnerCanFreeIt()
    {
        using TestLayer t = Install();
        const nint Pcm = 0x7000;
        var engine = new AlsaEngineRedirection(new FailsOnOpen(_redirection), format => 16);

        Assert.Throws<InvalidOperationException>(() => engine.PlaybackOpened(Pcm, "default", 1));

        Assert.False(engine.Holds(Pcm), "a pcm the target did not take is forgotten, so the owner frees it");
        Assert.Null(engine.Close(Pcm));
        Assert.Equal(0, _redirection.OpenStreams);
    }

    [Fact]
    public void Replacements_AreTheOwnersAndOnlyThePatchedOriginalsAreRemembered()
    {
        using TestLayer t = Install();
        IReadOnlyDictionary<string, nint> replacements = new Dictionary<string, nint>(StringComparer.Ordinal) { ["snd_pcm_open"] = 0x10 };

        Assert.Empty(_engine.Patch(ElfJumpSlots.Find("/libSystem.Native.so"), replacements));

        Assert.Same(_redirection, _engine.Target);
        Assert.Empty(_patcher!.ReplacedSlots);
        Assert.Throws<KeyNotFoundException>(() => _engine.Original("snd_pcm_open"));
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
        using var stream = new AlsaPlaybackStream(new AlsaEnginePcm(0x10), "default");

        bool accepted = stream.Configure(format, access, channels, rate, latency);

        Assert.Equal(format == Float32 && channels == 8, accepted);
        Assert.Equal(accepted ? 2 * AlsaPlaybackStream.PeriodFrames : 0, stream.BufferFrames);
        Assert.Equal(0, stream.Write(ReadOnlySpan<byte>.Empty, 0));
    }

    [Fact]
    public void APlaybackStream_JoinsTheMixerItself_AndLeavesItInItsOwnDispose()
    {
        using TestLayer t = Install();
        var stream = new AlsaPlaybackStream(new AlsaEnginePcm(0x10), "default");
        try
        {
            stream.Join();
            stream.Join();
            Assert.Equal(1, _core.RegisteredSources);
        }
        finally
        {
            stream.Dispose();
        }

        Assert.Equal(0, _core.RegisteredSources);
        stream.Leave();
        Assert.Equal(0, _core.RegisteredSources);
    }

    // The test's layer: the mixer core, and the real image patcher wrapped so nothing is patched (this process's
    // libSystem.Native.so imports no snd_pcm_* function).
    private TestLayer Install()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Use(_core);
        t.Wrap<IImagePatcher>(real => _patcher = new ImagePatcherProbe(real));
        return t;
    }

    // Chromium opens the default device for playback; the owner hands it a numbered pcm.
    private nint OpenPlayback()
    {
        nint pcm = _nextPcm += 0x10;
        _engine.PlaybackOpened(pcm, "default", 1);
        return pcm;
    }

    private int? SetParams(nint pcm, int format, uint channels, uint rate, uint latency) =>
        _engine.SetParams(pcm, format, Interleaved, channels, rate, 1, latency);

    private void RunControlCalls(nint pcm)
    {
        Assert.Equal(0, _engine.Control(pcm, "drain"));
        Assert.Equal(0, _engine.Control(pcm, "drop"));
        Assert.Equal(AlsaPlaybackStream.Setup, _engine.Control(pcm, "state"));
        Assert.Equal(AlsaPlaybackStream.PeriodFrames, _engine.Delay(pcm));
        Assert.Equal(0, _engine.Control(pcm, "prepare"));
        Assert.Equal(0, _engine.Control(pcm, "start"));
        Assert.Equal(AlsaPlaybackStream.Running, _engine.Control(pcm, "state"));
        Assert.Equal(0, _engine.Control(pcm, "resume"));
        Assert.Equal(0, _engine.Recover(pcm, -32));
        Assert.Equal(AlsaPlaybackStream.Prepared, _engine.Control(pcm, "state"));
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
        Assert.Equal(8, _engine.FrameBytes(pcm));
        Assert.Equal(600, _engine.Write(pcm, bytes, 600));
        Assert.Equal(AlsaPlaybackStream.Running, _engine.Control(pcm, "state"));
        Assert.Equal(360, _engine.Available(pcm));
        Assert.Equal(600 + AlsaPlaybackStream.PeriodFrames, _engine.Delay(pcm));

        // A non-blocking device takes only the free frames, then nothing.
        Assert.Equal(360, _engine.Write(pcm, bytes, 600));
        Assert.Equal(Again, _engine.Write(pcm, bytes, 600));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.1f, left[100], 6);
        Assert.Equal(-0.1f, right[100], 6);
    }

    // The Linux library's redirection, except that taking a playback pcm fails. (Out of memory, the failure a target can
    // have, is reserved to the runtime; the redirection forgets the pcm on any failure.)
    private sealed class FailsOnOpen(IAlsaRedirectionTarget inner) : IAlsaRedirectionTarget
    {
        public void PlaybackOpened(Handle pcm, string device, int mode) => throw new InvalidOperationException("The target could not take the pcm.");

        public void CaptureOpened(string device, int mode, int result, Handle? pcm) => inner.CaptureOpened(device, mode, result, pcm);

        public void PassedThrough(Handle pcm, string callName) => inner.PassedThrough(pcm, callName);

        public int SetParams(Handle pcm, AlsaPcmParams requested) => inner.SetParams(pcm, requested);

        public int Control(Handle pcm, string callName) => inner.Control(pcm, callName);

        public long Available(Handle pcm) => inner.Available(pcm);

        public long Write(Handle pcm, ReadOnlySpan<byte> interleaved, long frames) => inner.Write(pcm, interleaved, frames);

        public long Delay(Handle pcm) => inner.Delay(pcm);

        public int Recover(Handle pcm, int failure) => inner.Recover(pcm, failure);

        public AlsaBufferSizes BufferSizes(Handle pcm) => inner.BufferSizes(pcm);

        public int Refuse(Handle pcm, string callName) => inner.Refuse(pcm, callName);

        public int Close(Handle pcm) => inner.Close(pcm);

        public bool Failed(Exception failure) => inner.Failed(failure);
    }
}
