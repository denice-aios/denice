// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Recording;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows browser audio of the normal build (production-audio-core), on every Windows test leg with no audio
/// endpoint needed: the redirected WASAPI client's state machine and clock, the enumerator's wrapping decisions, the
/// SAPI stream, the wave-out redirection, import-slot patching, the mixer output's render loop over a fake endpoint and
/// its default-device changes, and the mixer's lifetime. The tests that use the redirection's process-wide state
/// are all in this class, whose tests xUnit runs one at a time.
/// </summary>
[SuppressMessage("Security", "S6640", Justification = "The WASAPI, SAPI and wave-out contracts take unmanaged buffers and formats.")]
[SuppressMessage("Reliability", "S3869", Justification = "The tests hand their own event handles to the redirected client, as Chromium does.")]
public sealed unsafe class WindowsBrowserAudioTests
{
    private const uint EventCallback = 0x00040000;
    private const int UnsupportedFormat = unchecked((int)0x88890008);
    private const int NotInitialized = unchecked((int)0x88890001);
    private const int AlreadyInitialized = unchecked((int)0x88890002);
    private const int BufferTooLarge = unchecked((int)0x88890006);
    private const int InvalidSize = unchecked((int)0x88890011);
    private const int DeviceInvalidated = unchecked((int)0x88890004);

    // Short waits (first-cycle polls, the fake device's period, the test's own polls) end at once on a clock that stands
    // still, so no deadline measured on it passes on a slow host; the outputs' threads alone decide each result.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();

    [Theory]
    [InlineData(1, 0, 48000, 32, true)]
    [InlineData(0, 0, 44100, 32, true)]
    [InlineData(0, 0, 48000, 24, false)]
    [InlineData(0, 0, 48000, 32, false)]
    [InlineData(0, 0, 48000, 16, false)]
    [InlineData(0, 0, 48000, 32, true)]
    public void InitializeAcceptsOnlySharedModeMixableFormats(int shareMode, int expectedStatus, int rate, int bits, bool floating)
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        byte* format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(new Span<byte>(format, WaveFormat.ExtensibleSize), rate, 2, bits, floating);
        bool mixable = shareMode == 0 && rate == 48000 && (bits == 16 || (bits == 32 && floating));

        int status = client.Initialize(shareMode, EventCallback, 400_000, 0, (nint)format, null);

        Assert.Equal(mixable ? expectedStatus : UnsupportedFormat, status);
        Assert.Equal(mixable ? 0 : UnsupportedFormat, client.IsFormatSupported(shareMode, (nint)format, null));
    }

    [Fact]
    public void InitializeOnlyOnceAndNotWithoutAFormat()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Assert.Equal(UnsupportedFormat, client.Initialize(0, EventCallback, 400_000, 0, 0, null));
        Initialize(client, 2, 400_000);
        Assert.Equal(AlreadyInitialized, client.Initialize(0, EventCallback, 400_000, 0, 0, null));
    }

    [Theory]
    [InlineData(0, 1920u)]
    [InlineData(100_000, 1920u)]
    [InlineData(400_000, 1920u)]
    [InlineData(1_000_000, 4800u)]
    [InlineData(100_000_000, 48000u)]
    public void TheBufferHoldsAtLeastFortyMillisecondsAndAtMostOneSecond(long duration, uint frames)
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        uint size;
        Assert.Equal(NotInitialized, client.GetBufferSize(&size));
        Initialize(client, 2, duration);
        Assert.Equal(0, client.GetBufferSize(&size));
        Assert.Equal(frames, size);
    }

    [Fact]
    public void TheClientReportsTheMixersFormatAndFixedTiming()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        nint mix;
        Assert.Equal(0, client.GetMixFormat(&mix));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), WaveFormat.Read(new ReadOnlySpan<byte>((void*)mix, WaveFormat.ExtensibleSize)));

        long latency;
        long period;
        long minimum;
        ulong frequency;
        uint characteristics;
        nint closest = 1;
        Assert.Equal(0, client.GetStreamLatency(&latency));
        Assert.Equal(0, client.GetDevicePeriod(&period, &minimum));
        Assert.Equal(0, client.GetDevicePeriod(null, null));
        Assert.Equal(0, client.GetFrequency(&frequency));
        Assert.Equal(0, client.GetCharacteristics(&characteristics));
        Assert.Equal((100_000L, 100_000L, 30_000L, 48000ul, 0u), (latency, period, minimum, frequency, characteristics));
        Assert.Equal(UnsupportedFormat, client.IsFormatSupported(0, 0, &closest));
        Assert.Equal(0, closest);
    }

    [Fact]
    public void BuffersAreRefusedBeforeInitializeAndBeyondTheirSize()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        nint data = 1;
        Assert.Equal(NotInitialized, client.GetBuffer(10, &data));
        Assert.Equal(0, data);
        Initialize(client, 2, 400_000);
        Assert.Equal(BufferTooLarge, client.GetBuffer(1921, &data));
        Assert.Equal(InvalidSize, client.ReleaseBuffer(1921, 0));
        Assert.Equal(0, client.GetBuffer(1920, &data));
        Assert.NotEqual(0, data);
    }

    [Fact]
    public void AStoppedStreamIsNotMixedAndAStartedOneSignalsEachCycle()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle()));
        Write(client, 1920, 0.25f);

        float[] left = Mix(client, 480);
        Assert.All(left, sample => Assert.Equal(0f, sample));
        Assert.False(signal.WaitOne(0));
        Assert.Equal(0ul, Position(client, out ulong idleCounter));
        Assert.Equal(0ul, idleCounter);

        Assert.Equal(0, client.Start());
        left = Mix(client, 480);
        Assert.All(left, sample => Assert.Equal(0.25f, sample));
        Assert.True(signal.WaitOne(0));
        Assert.Equal(480ul, Position(client, out ulong counter));
        Assert.True(counter > 0);
        Assert.Equal(1440u, Padding(client));

        // The borrowed handle stays Chromium's: replacing or disposing the client never closes it.
        Assert.Equal(0, client.SetEventHandle(0));
        _ = Mix(client, 480);
        Assert.False(signal.WaitOne(0));
    }

    [Fact]
    public void SixteenBitAndMonoStreamsBecomeFloatStereo()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        byte* format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(new Span<byte>(format, WaveFormat.ExtensibleSize), 48000, 1, 16, floating: false);
        Assert.Equal(0, client.Initialize(0, EventCallback, 400_000, 0, (nint)format, null));
        nint data;
        Assert.Equal(0, client.GetBuffer(1920, &data));
        new Span<short>((void*)data, 1920).Fill(16384);
        Assert.Equal(0, client.ReleaseBuffer(1920, 0));
        Assert.Equal(0, client.Start());

        float[] left = new float[480];
        float[] right = new float[480];
        client.MixInto(left, right, 0, 0);

        Assert.All(left, sample => Assert.Equal(0.5f, sample));
        Assert.All(right, sample => Assert.Equal(0.5f, sample));
    }

    [Fact]
    public void ASilentReleaseQueuesSilenceThatStillAdvancesTheClock()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Initialize(client, 2, 400_000);
        nint data;
        Assert.Equal(0, client.GetBuffer(1920, &data));
        new Span<float>((void*)data, 3840).Fill(0.75f);
        Assert.Equal(0, client.ReleaseBuffer(1920, 0x2));
        Assert.Equal(0, client.Start());

        Assert.All(Mix(client, 960), sample => Assert.Equal(0f, sample));
        Assert.Equal(960ul, Position(client, out _));
    }

    [Fact]
    public void AStreamStartsOnlyOnceHalfItsMinimumBufferHasArrived()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.Start());
        Write(client, 959, 0.5f);
        Assert.All(Mix(client, 240), sample => Assert.Equal(0f, sample));
        Assert.Equal(0ul, Position(client, out _));

        Write(client, 1, 0.5f);
        Assert.All(Mix(client, 240), sample => Assert.Equal(0.5f, sample));
        Assert.Equal(240ul, Position(client, out _));
    }

    [Fact]
    public void TheClientServesItsRenderClientAndClockOnly()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Guid render = typeof(IAudioRenderClient).GUID;
        Guid clock = typeof(IAudioClock).GUID;
        Guid volume = new("93014887-242D-4068-8A15-CF5E93B90FE3");
        nint service;

        Assert.Equal(0, client.GetService(&render, &service));
        Assert.NotEqual(0, service);
        _ = ComNative.Release(service);
        Assert.Equal(0, client.GetService(&clock, &service));
        Assert.NotEqual(0, service);
        _ = ComNative.Release(service);
        Assert.Equal(ComNative.NoInterface, client.GetService(&volume, &service));
        Assert.Equal(0, service);
    }

    [Fact]
    public void InitializeJoinsTheMixerAndDisposeLeavesIt()
    {
        var core = new MixerCore();
        core.UseClock(_clock);
        WasapiRedirectedClient.Mixer = core;
        try
        {
            var client = new WasapiRedirectedClient(_clock, "endpoint");
            Initialize(client, 2, 400_000);
            Assert.Equal(1, core.RegisteredSources);
            Assert.Equal(0, client.Start());
            Write(client, 1920, 0.125f);

            float[] left = new float[480];
            float[] right = new float[480];
            core.RenderCycle(left, right, 0);
            Assert.All(left, sample => Assert.Equal(0.125f, sample));

            client.Dispose();
            Assert.Equal(0, core.RegisteredSources);
        }
        finally
        {
            WasapiRedirectedClient.Mixer = null;
        }
    }

    [Fact]
    public void TheDefaultRenderEndpointIsWrappedSoItsClientIsDenices()
    {
        var real = new FakeEndpoint("{render}", 0);
        var enumerator = new FakeEnumerator { Default = _ => real };
        var redirecting = new RedirectingEnumerator(enumerator, _clock);

        nint device;
        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(0, 0, &device));
        IMMDevice wrapped = ComNative.Wrap<IMMDevice>(device);

        Assert.Equal("{render}", Id(wrapped));
        AssertDeniceClient(wrapped);
        Assert.Equal(0, real.Activations);

        // Every other interface is the real device's.
        Guid other = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        nint instance;
        Assert.Equal(ComNative.NoInterface, wrapped.Activate(&other, ComNative.AllContexts, 0, &instance));
        Assert.Equal(1, real.Activations);
        uint state;
        Assert.Equal(0, wrapped.GetState(&state));
        Assert.Equal(1u, state);
        nint store;
        Assert.Equal(ComNative.NotImplemented, wrapped.OpenPropertyStore(0, &store));

        // The wrapper is a render endpoint.
        nint endpoint = ComNative.QueryInterface(device, typeof(IMMEndpoint).GUID);
        Assert.NotEqual(0, endpoint);
        int flow;
        Assert.Equal(0, ComNative.Wrap<IMMEndpoint>(endpoint).GetDataFlow(&flow));
        Assert.Equal(0, flow);
        _ = ComNative.Release(endpoint);
        _ = ComNative.Release(device);
    }

    [Fact]
    public void ACaptureDefaultEndpointStaysReal()
    {
        var real = new FakeEndpoint("{capture}", 1);
        var redirecting = new RedirectingEnumerator(new FakeEnumerator { Default = _ => real }, _clock);

        nint device;
        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(1, 0, &device));
        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(real, managed);
        _ = ComNative.Release(device);
    }

    [Fact]
    public void WithNoDefaultRenderEndpointTheNormalBuildReportsNone()
    {
        var redirecting = new RedirectingEnumerator(new FakeEnumerator(), _clock);
        nint device;
        int status = redirecting.GetDefaultAudioEndpoint(0, 0, &device);
#if DENICE_AUDIO_REDIRECTION_PROOF
        // The proof build supplies its one virtual endpoint on hosts with none.
        Assert.Equal(0, status);
        IMMDevice virtualDevice = ComNative.Wrap<IMMDevice>(device);
        Assert.Equal(RedirectingEnumerator.VirtualId, Id(virtualDevice));
        AssertDeniceClient(virtualDevice);
#else
        Assert.Equal(ComNative.NotFound, status);
        Assert.Equal(0, device);
#endif
    }

    [Fact]
    public void AnExplicitRenderDeviceIsWrappedAndACaptureDeviceIsNot()
    {
        var enumerator = new FakeEnumerator();
        var speakers = new FakeEndpoint("{speakers}", 0);
        var microphone = new FakeEndpoint("{microphone}", 1);
        enumerator.Add("{speakers}", speakers);
        enumerator.Add("{microphone}", microphone);
        var redirecting = new RedirectingEnumerator(enumerator, _clock);

        nint device;
        fixed (char* id = "{speakers}")
        {
            Assert.Equal(0, redirecting.GetDevice((nint)id, &device));
        }

        IMMDevice wrapped = ComNative.Wrap<IMMDevice>(device);
        _ = ComNative.Release(device);
        Assert.Equal("{speakers}", Id(wrapped));
        AssertDeniceClient(wrapped);
        Assert.Equal(0, speakers.Activations);

        fixed (char* id = "{microphone}")
        {
            Assert.Equal(0, redirecting.GetDevice((nint)id, &device));
        }

        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(microphone, managed);
        _ = ComNative.Release(device);

        fixed (char* id = "{missing}")
        {
            Assert.Equal(ComNative.NotFound, redirecting.GetDevice((nint)id, &device));
        }
    }

    [Fact]
    public void EnumerationAndNotificationsGoToTheRealEnumerator()
    {
        var enumerator = new FakeEnumerator { EnumStatus = ComNative.NotImplemented };
        var redirecting = new RedirectingEnumerator(enumerator, _clock);
        nint devices;
        int status = redirecting.EnumAudioEndpoints(1, 1, &devices);
        Assert.Equal(ComNative.NotImplemented, status);

        Assert.Equal(0, redirecting.RegisterEndpointNotificationCallback(42));
        Assert.Equal(42, enumerator.Registered);
        Assert.Equal(0, redirecting.UnregisterEndpointNotificationCallback(42));
        Assert.Equal(0, enumerator.Registered);
        Assert.Equal(1, enumerator.Unregistered);
    }

    [Fact]
    public void LibcefsDeviceEnumeratorIsDenicesOverTheRealOne()
    {
        WithCom(() =>
        {
            var core = new MixerCore();
            var context = new RedirectionContext(core, _clock);
            Guid clsid = WindowsAudioRedirection.DeviceEnumerator;
            Guid iid = typeof(IMMDeviceEnumerator).GUID;
            nint instance;

            Assert.Equal(0, WindowsAudioRedirection.CreateInstance(context, &clsid, 0, ComNative.AllContexts, &iid, &instance));
            Assert.True(ComWrappers.TryGetObject(instance, out object? managed));
            Assert.IsType<RedirectingEnumerator>(managed);
            _ = ComNative.Release(instance);
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void LibcefsSapiVoiceSpeaksIntoTheMixer()
    {
        WithCom(() =>
        {
            var core = new MixerCore();
            var context = new RedirectionContext(core, _clock);
            Guid clsid = WindowsAudioRedirection.SpVoice;
            Guid unknown = new("00000000-0000-0000-C000-000000000046");
            nint voice;

            Assert.Equal(0, WindowsAudioRedirection.CreateInstance(context, &clsid, 0, ComNative.AllContexts, &unknown, &voice));
            Assert.NotEqual(0, voice);
            Assert.False(ComWrappers.TryGetObject(voice, out _));
            _ = ComNative.Release(voice);

            // ISpVoice::SetOutput accepted DENICE's 48 kHz 16-bit mono stream; a refusal would be the mixer's failure.
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void EveryOtherClassIsCreatedUnchanged()
    {
        WithCom(() =>
        {
            var core = new MixerCore();
            var context = new RedirectionContext(core, _clock);
            Guid globalInterfaceTable = new("00000323-0000-0000-C000-000000000046");
            Guid unregistered = new("D3B1C1A0-1E5B-4F3A-9C77-0DE41CE00001");
            Guid unknown = new("00000000-0000-0000-C000-000000000046");
            nint instance;

            Assert.Equal(0, WindowsAudioRedirection.CreateInstance(context, &globalInterfaceTable, 0, ComNative.AllContexts, &unknown, &instance));
            Assert.False(ComWrappers.TryGetObject(instance, out _));
            _ = ComNative.Release(instance);
            Assert.Equal(unchecked((int)0x80040154), WindowsAudioRedirection.CreateInstance(context, &unregistered, 0, ComNative.AllContexts, &unknown, &instance));
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void AClassObjectRequestForARedirectedClassIsReported()
    {
        var core = new MixerCore();
        var context = new RedirectionContext(core, _clock);

        WindowsAudioRedirection.CheckClassObject(context, new Guid("00000323-0000-0000-C000-000000000046"));
        Assert.Null(core.Failure);
        WindowsAudioRedirection.CheckClassObject(context, WindowsAudioRedirection.DeviceEnumerator);
        Assert.Contains("CoGetClassObject", core.Failure, StringComparison.Ordinal);
        Assert.Contains("outside the mix", core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void PageSpeechIsQueuedAtTheMixerRateAndPlayedOnBothChannels()
    {
        var core = new MixerCore();
        core.UseClock(_clock);
        var stream = new SapiOutputStream(core, _clock);
        Guid formatId;
        nint format;
        Assert.Equal(0, stream.GetFormat(&formatId, &format));
        Assert.Equal(new Guid("C31ADBAE-527F-4ff5-A230-F62BB61FF70C"), formatId);
        Assert.Equal(new WaveFormat(0xFFFE, 1, 48000, 16, false), WaveFormat.Read(new ReadOnlySpan<byte>((void*)format, WaveFormat.ExtensibleSize)));

        short[] speech = Enumerable.Repeat((short)8192, 480).ToArray();
        uint written;
        fixed (short* data = speech)
        {
            Assert.Equal(0, stream.Write(data, 960, &written));
        }

        Assert.Equal(960u, written);
        Assert.Equal(480, core.SpeechFramesQueued);
        float[] left = new float[480];
        float[] right = new float[480];
        core.RenderCycle(left, right, 0);
        Assert.All(left, sample => Assert.Equal(0.25f, sample));
        Assert.All(right, sample => Assert.Equal(0.25f, sample));
        Assert.Equal(480, core.SpeechFramesMixed);

        ulong position;
        Assert.Equal(0, stream.Seek(0, 1, &position));
        Assert.Equal(960ul, position);
        Assert.Equal(ComNative.NotImplemented, stream.Seek(4, 0, null));
        byte* statistics = stackalloc byte[80];
        Assert.Equal(0, stream.Stat(statistics, 0));
        Assert.Equal(960ul, *(ulong*)(statistics + 8));
        nint clone;
        Assert.Equal(ComNative.NotImplemented, stream.Clone(&clone));
        Assert.Equal(0, clone);
        Assert.Equal(ComNative.NotImplemented, stream.Read(null, 0, null));
        Assert.Equal(0, stream.SetSize(0));
        Assert.Equal(0, stream.Commit(0));
        Assert.Equal(ComNative.NotImplemented, stream.Revert());
        Assert.Equal(ComNative.NotImplemented, stream.CopyTo(0, 0, null, null));
        Assert.Equal(ComNative.NotImplemented, stream.LockRegion(0, 0, 0));
        Assert.Equal(ComNative.NotImplemented, stream.UnlockRegion(0, 0, 0));
    }

    [Fact]
    public void WaveOutStreamsJoinTheMixerAndNeverReachADevice()
    {
        var core = new MixerCore();
        core.UseClock(_clock);
        WaveOutRedirection.Use(new RedirectionContext(core, _clock));
        using var completion = new EventWaitHandle(false, EventResetMode.AutoReset);
        byte* header = stackalloc byte[48];
        new Span<byte>(header, 48).Clear();
        short[] samples = Enumerable.Repeat((short)-16384, 1920 * 2).ToArray();

        Assert.Equal(1u, ((delegate* unmanaged<uint>)WaveOut("waveOutGetNumDevs"))());
        Assert.Equal(0u, OpenWaveOut(48000, 0, 0x1, out _));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(0u, OpenWaveOut(48000, completion.SafeWaitHandle.DangerousGetHandle(), 0x50000, out nint handle));
        Assert.Equal(1, core.RegisteredSources);
        fixed (short* data = samples)
        {
            *(nint*)header = (nint)data;
            *(uint*)(header + 8) = (uint)(samples.Length * 2);
            Assert.Equal(0u, HeaderCall("waveOutPrepareHeader", handle, header));
            Assert.Equal(2u, *(uint*)(header + 24));
            Assert.Equal(0u, HeaderCall("waveOutWrite", handle, header));
        }

        // Written means done: the header is marked done and Chromium's event is signalled.
        Assert.Equal(3u, *(uint*)(header + 24));
        Assert.True(completion.WaitOne(0));
        AssertCycle(core, -0.5f);

        // Paused, nothing is mixed; restarted, the stream continues; reset discards what is queued.
        Assert.Equal(0u, HandleCall("waveOutPause", handle));
        AssertCycle(core, 0f);
        Assert.Equal(0u, HandleCall("waveOutRestart", handle));
        AssertCycle(core, -0.5f);
        Assert.Equal(0u, HandleCall("waveOutReset", handle));
        AssertCycle(core, 0f);

        Assert.Equal(0u, HeaderCall("waveOutUnprepareHeader", handle, header));
        Assert.Equal(1u, *(uint*)(header + 24));
        Assert.Equal(0u, HandleCall("waveOutClose", handle));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(5u, HeaderCall("waveOutWrite", handle, header));
        Assert.Null(core.Failure);
    }

    [Fact]
    public void AWaveOutFormatTheMixerCannotTakeIsRefusedAndReported()
    {
        var core = new MixerCore();
        WaveOutRedirection.Use(new RedirectionContext(core, _clock));

        Assert.Equal(32u, OpenWaveOut(44100, 0, 0, out nint handle));

        Assert.Equal(0, handle);
        Assert.Equal(0, core.RegisteredSources);
        Assert.Contains("44100 Hz", core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportSlotsOfALoadedModuleAreFoundAndPatchedInPlace()
    {
        WithCom(() =>
        {
            PeImports ole32 = PeImports.Find("ole32.dll");
            Assert.NotEqual(0, ole32.Module);
            Assert.True(ole32.Size > 0);
            string key = ole32.Keys.First(name => !name.StartsWith(PeImportTable.DelayPrefix, StringComparison.Ordinal));
            nint slot = ole32.Slot(key);
            Assert.InRange(slot, ole32.Module, ole32.Module + (nint)ole32.Size - 1);

            // Patching a slot with the value it already holds proves the write path and changes nothing.
            nint current = *(nint*)slot;
            Assert.Equal(current, ole32.Patch(key, current));
            Assert.Equal(current, *(nint*)slot);

            Assert.Equal(0, ole32.Slot("ole32.dll!NoSuchImport"));
            Assert.Equal("libcef.dll has no import slot ole32.dll!NoSuchImport.", Assert.Throws<InvalidOperationException>(() => ole32.Patch("ole32.dll!NoSuchImport", 0)).Message);
        });

        Assert.Equal("denice-not-loaded.dll is not loaded.", Assert.Throws<InvalidOperationException>(() => PeImports.Find("denice-not-loaded.dll")).Message);
    }

    [Fact]
    public void ABorrowedEventIsSignalledButNeverClosed()
    {
        using (BorrowedEvent? none = BorrowedEvent.Create(0))
        {
            Assert.Null(none);
        }

        using var owned = new EventWaitHandle(false, EventResetMode.AutoReset);
        BorrowedEvent? borrowed = BorrowedEvent.Create(owned.SafeWaitHandle.DangerousGetHandle());
        Assert.NotNull(borrowed);
        borrowed.Set();
        Assert.True(owned.WaitOne(0));
        borrowed.Dispose();
        Assert.True(owned.Set());
        Assert.True(owned.WaitOne(0));
    }

    [Theory]
    [InlineData(960u, 0u, 960)]
    [InlineData(960u, 720u, 240)]
    [InlineData(960u, 960u, 0)]
    [InlineData(960u, 1000u, 0)]
    public void ACycleFillsTheBuffersFreePart(uint buffer, uint padding, int expected)
    {
        Assert.Equal(expected, WasapiMixerOutput.FreeFrames(buffer, padding));
    }

    [Fact]
    public void PlanarCyclesInterleaveIntoTheEndpointsStereoBuffer()
    {
        float[] stereo = new float[6];
        WasapiMixerOutput.Interleave([1f, 2f, 3f], [-1f, -2f, -3f], stereo);
        Assert.Equal(new[] { 1f, -1f, 2f, -2f, 3f, -3f }, stereo);
    }

    [Fact]
    public void ACyclesOutputTimeIsNowPlusWhatIsQueuedAheadOfIt()
    {
        Assert.Equal(2_000_000_000L, WasapiMixerOutput.OutputNanoseconds(20_000_000, 10_000_000, 0));
        Assert.Equal(2_010_000_000L, WasapiMixerOutput.OutputNanoseconds(20_000_000, 10_000_000, 480));
    }

    [Fact]
    public void TheOutputPlaysTheDefaultEndpointInSharedEventDrivenAutoConvertedMode()
    {
        using var client = new FakeAudioClient(_clock);
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        var failures = new List<string>();
        var render = new ConstantRender(0.25f, -0.5f);
        using var output = new WasapiMixerOutput(() => enumerator, failures.Add);

        output.Start(render, _clock);

        Assert.True(output.Cycles > 0);
        Assert.Equal(0, client.ShareMode);
        Assert.Equal(0x88040000u, client.Flags);
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), client.Format);
        Assert.Equal(FakeAudioClient.BufferFrames, client.SilentFrames);
        Assert.True(client.IsStarted);
        Assert.NotEqual(0, enumerator.Registered);
        WaitUntil(() => client.Written.Length >= 480, "the output wrote no rendered cycle");
        float[] written = client.Written;
        for (int frame = 0; frame < written.Length / 2; frame++)
        {
            Assert.Equal(0.25f, written[frame * 2]);
            Assert.Equal(-0.5f, written[(frame * 2) + 1]);
        }

        Assert.True(render.LastHostNanoseconds > 0);
        output.Stop();
        Assert.False(client.IsStarted);
        Assert.Equal(0, enumerator.Registered);
        Assert.Equal(1, enumerator.Unregistered);
        Assert.Empty(failures);

        // A second Stop changes nothing.
        output.Stop();
        Assert.Equal(1, enumerator.Unregistered);
    }

    [Fact]
    public void TheOutputReopensOnANewDefaultRenderEndpoint()
    {
        var clients = new List<FakeAudioClient>();
        var enumerator = new FakeEnumerator
        {
            Default = flow =>
            {
                var client = new FakeAudioClient(_clock);
                lock (clients)
                {
                    clients.Add(client);
                }

                return new FakeEndpoint("{default}", flow, client);
            },
        };
        var failures = new List<string>();
        using var output = new WasapiMixerOutput(() => enumerator, failures.Add);
        output.Start(new ConstantRender(0.5f, 0.5f), _clock);
        IMMNotificationClient notifications = ComNative.Wrap<IMMNotificationClient>(enumerator.Registered);

        // Other roles, flows and notifications do not move the output.
        Assert.Equal(0, notifications.OnDefaultDeviceChanged(0, 2, 0));
        Assert.Equal(0, notifications.OnDefaultDeviceChanged(1, 0, 0));
        Assert.Equal(0, notifications.OnDeviceAdded(0));
        Assert.Equal(0, notifications.OnDeviceRemoved(0));
        Assert.Equal(0, notifications.OnDeviceStateChanged(0, 4));
        Assert.Equal(0, notifications.OnPropertyValueChanged(0, 0));
        Assert.Equal(0, output.Reopened);

        Assert.Equal(0, notifications.OnDefaultDeviceChanged(0, 0, 0));
        WaitUntil(() => output.Reopened == 1, "the output did not reopen on the new default endpoint");
        WaitUntil(() => clients[1].Written.Length > 0, "the reopened stream rendered nothing");
        Assert.Equal(1, clients[0].Stops);
        Assert.Equal(2, enumerator.DefaultCalls);
        Assert.Empty(failures);
        output.Stop();
        foreach (FakeAudioClient client in clients)
        {
            client.Dispose();
        }
    }

    [Fact]
    public void ALostEndpointIsReportedOnceAndTheOutputKeepsReopeningTheDefault()
    {
        using var first = new FakeAudioClient(_clock);
        using var second = new FakeAudioClient(_clock);
        bool reopened = false;
        var enumerator = new FakeEnumerator();
        enumerator.Default = flow =>
        {
            FakeAudioClient client = reopened ? second : first;
            reopened = true;
            return new FakeEndpoint("{default}", flow, client);
        };
        var failures = new List<string>();
        using var output = new WasapiMixerOutput(() => enumerator, message =>
        {
            lock (failures)
            {
                failures.Add(message);
            }
        });
        output.Start(new ConstantRender(0.5f, 0.5f), _clock);

        // The device disappears and, for a while, no default endpoint exists: one failure, then retries.
        Func<int, FakeEndpoint>? factory = enumerator.Default;
        enumerator.Default = null;
        first.PaddingStatus = DeviceInvalidated;
        WaitUntil(() => enumerator.DefaultCalls >= 3, "the output did not retry the default endpoint");
        Assert.Single(failures);
        Assert.Contains("lost its render endpoint (the stream failed with 0x88890004)", failures[0], StringComparison.Ordinal);

        enumerator.Default = factory;
        WaitUntil(() => second.Written.Length > 0, "the output did not resume on the returned endpoint");
        Assert.Single(failures);
        output.Stop();
    }

    [Fact]
    public void AnOutputThatCannotOpenTheDefaultEndpointFailsItsStartWithTheCause()
    {
        using var output = new WasapiMixerOutput(() => new FakeEnumerator(), _ => { });
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => output.Start(new ConstantRender(0, 0), _clock));
        Assert.Equal("The Windows audio output could not start on the default render endpoint: IMMDeviceEnumerator::GetDefaultAudioEndpoint failed with 0x80070490.", failure.Message);

        using var client = new FakeAudioClient(_clock) { InitializeStatus = UnsupportedFormat };
        using var refused = new WasapiMixerOutput(() => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) }, _ => { });
        failure = Assert.Throws<InvalidOperationException>(() => refused.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IAudioClient::Initialize failed with 0x88890008.", failure.Message, StringComparison.Ordinal);

        using var noClient = new WasapiMixerOutput(() => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow) }, _ => { });
        failure = Assert.Throws<InvalidOperationException>(() => noClient.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IMMDevice::Activate(IAudioClient) failed with 0x80004002.", failure.Message, StringComparison.Ordinal);

        using var broken = new WasapiMixerOutput(() => throw new InvalidOperationException("no enumerator"), _ => { });
        failure = Assert.Throws<InvalidOperationException>(() => broken.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("no enumerator", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSystemOutputPlaysOrFailsItsStartWithTheEndpointCause()
    {
        // Hosted runners have no render endpoint; a machine with one plays this silent render briefly.
        var failures = new List<string>();
        using WasapiMixerOutput output = WasapiMixerOutput.Create(failures.Add);
        Exception? failure = Record.Exception(() => output.Start(new ConstantRender(0, 0), _clock));
        if (failure is null)
        {
            Assert.True(output.Cycles > 0);
            output.Stop();
        }
        else
        {
            InvalidOperationException refusal = Assert.IsType<InvalidOperationException>(failure);
            Assert.StartsWith("The Windows audio output could not start on the default render endpoint: ", refusal.Message, StringComparison.Ordinal);
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void TheMixerPlaysItsOutputFromStartUntilDisposed()
    {
        using var output = new FakeMixerOutput();
        MixerCore? given = null;
        using var audio = WindowsBrowserAudio.Create(core =>
        {
            given = core;
            return output;
        });
        Assert.False(audio.IsStarted);
        Assert.Null(audio.Clock);

        audio.Start(_clock);

        Assert.True(audio.IsStarted);
        Assert.Same(_clock, audio.Clock);
        Assert.Same(audio.Core, given);
        Assert.True(output.Cycles > 0);
        Assert.True(audio.Core.Cycles > 0);
        Assert.Equal("The browser audio output has already started.", Assert.Throws<InvalidOperationException>(() => audio.Start(_clock)).Message);

        audio.Dispose();
        Assert.False(audio.IsStarted);
        audio.Dispose();
    }

    [Fact]
    public void AMixerWhoseOutputCannotStartReleasesItAndThrows()
    {
        using var output = new ThrowingOutput();
        using var audio = WindowsBrowserAudio.Create(_ => output);
        Assert.Equal("no device", Assert.Throws<InvalidOperationException>(() => audio.Start(_clock)).Message);
        Assert.True(output.Disposed);
        Assert.False(audio.IsStarted);
        Assert.Throws<ArgumentNullException>(() => WindowsBrowserAudio.Create(null!));
        Assert.Throws<ArgumentNullException>(() => audio.Start(null!));
    }

    [Fact]
    public void TheWindowsBrowserNeedsItsMixer()
    {
        Assert.Throws<ArgumentNullException>(() => CefPlatformBrowser.Create((BrowserMixer)null!));
    }

    [Fact]
    public void WithoutARecorderABrowserAudioFailureIsNotARecordingFailure()
    {
        IPlatformDesktop desktop = WindowsDesktop.Create(new BrowserGpuCopyTermination(FakeEnvironment.Create(SystemServicesBuilder.Real().Build().Environment.GetHomeDirectory())));
        var sink = (IPlatformBrowserAudioSink)desktop;
        float[] samples = new float[480];
        fixed (float* data = samples)
        {
            nint* planes = stackalloc nint[2] { (nint)data, (nint)data };
            sink.OnAudioStarted(2, 48000);
            sink.OnAudioPacket((nint)planes, 480, 1000);
            sink.OnAudioStopped();
        }

        sink.OnAudioError("The browser audio output failed.");

        Assert.Equal("The browser audio output failed.", desktop.LastAudioError);
        Assert.Null(desktop.LastRecordingError);
    }

    private static void WithCom(Action body)
    {
        // The recorder's balanced COM lifetime joins the test thread to the multithreaded apartment.
        using MfNative.Session session = MfNative.OpenSession();
        body();
    }

    private static nint WaveOut(string name) => WaveOutRedirection.Replacements["winmm.dll!" + name];

    private static uint OpenWaveOut(int rate, nint callback, uint flags, out nint handle)
    {
        byte* format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(new Span<byte>(format, WaveFormat.ExtensibleSize), rate, 2, 16, floating: false);
        nint opened = 0;
        uint status = ((delegate* unmanaged<nint*, uint, nint, nint, nint, uint, uint>)WaveOut("waveOutOpen"))(&opened, 0, (nint)format, callback, 0, flags);
        handle = opened;
        return status;
    }

    private static uint HeaderCall(string name, nint handle, byte* header) =>
        ((delegate* unmanaged<nint, nint, uint, uint>)WaveOut(name))(handle, (nint)header, 48);

    private static uint HandleCall(string name, nint handle) => ((delegate* unmanaged<nint, uint>)WaveOut(name))(handle);

    private static void AssertCycle(MixerCore core, float expected)
    {
        float[] left = new float[240];
        float[] right = new float[240];
        core.RenderCycle(left, right, 0);
        Assert.All(left, sample => Assert.Equal(expected, sample));
        Assert.All(right, sample => Assert.Equal(expected, sample));
    }

    private static string Id(IMMDevice device)
    {
        nint id;
        Assert.Equal(0, device.GetId(&id));
        return new string((char*)id);
    }

    private static void AssertDeniceClient(IMMDevice device)
    {
        Guid iid = typeof(IAudioClient).GUID;
        nint client;
        Assert.Equal(0, device.Activate(&iid, ComNative.AllContexts, 0, &client));
        Assert.True(ComWrappers.TryGetObject(client, out object? managed));
        Assert.IsType<WasapiRedirectedClient>(managed);
        _ = ComNative.Release(client);
    }

    private static void Initialize(WasapiRedirectedClient client, int channels, long duration)
    {
        byte* format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(new Span<byte>(format, WaveFormat.ExtensibleSize), 48000, channels, 32, floating: true);
        Assert.Equal(0, client.Initialize(0, EventCallback, duration, 0, (nint)format, null));
    }

    private static void Write(WasapiRedirectedClient client, int frames, float level)
    {
        nint data;
        Assert.Equal(0, client.GetBuffer((uint)frames, &data));
        new Span<float>((void*)data, frames * 2).Fill(level);
        Assert.Equal(0, client.ReleaseBuffer((uint)frames, 0));
    }

    private static float[] Mix(WasapiRedirectedClient client, int frames)
    {
        float[] left = new float[frames];
        float[] right = new float[frames];
        client.MixInto(left, right, 0, 0);
        return left;
    }

    private static ulong Position(WasapiRedirectedClient client, out ulong counter)
    {
        ulong position;
        ulong reported;
        Assert.Equal(0, client.GetPosition(&position, &reported));
        Assert.Equal(0, client.GetPosition(&position, null));
        counter = reported;
        return position;
    }

    private static uint Padding(WasapiRedirectedClient client)
    {
        uint frames;
        Assert.Equal(0, client.GetCurrentPadding(&frames));
        return frames;
    }

    private void WaitUntil(Func<bool> condition, string failure)
    {
        long started = _clock.GetTimestamp();
        while (!condition())
        {
            Assert.True(_clock.GetElapsedTime(started) < TimeSpan.FromSeconds(10), failure);
            Task.Delay(TimeSpan.FromMilliseconds(5), _clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>Renders one constant level per channel and keeps the last cycle's output time.</summary>
    /// <param name="leftLevel">The left level.</param>
    /// <param name="rightLevel">The right level.</param>
    private sealed class ConstantRender(float leftLevel, float rightLevel) : IMixerRender
    {
        private long _host;

        internal long LastHostNanoseconds => Interlocked.Read(ref _host);

        public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds)
        {
            left.Fill(leftLevel);
            right.Fill(rightLevel);
            Interlocked.Exchange(ref _host, hostNanoseconds);
        }
    }

    /// <summary>An output whose device cannot start.</summary>
    private sealed class ThrowingOutput : IMixerOutput
    {
        internal bool Disposed { get; private set; }

        public void Start(IMixerRender render, TimeProvider clock) => throw new InvalidOperationException("no device");

        public void Stop()
        {
            // Nothing started.
        }

        public void Dispose() => Disposed = true;
    }
}
