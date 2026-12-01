// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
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
[SuppressMessage("Reliability", "S3869", Justification = "The tests hand their own event handles to the redirected client, as Chromium does.")]
public sealed class WindowsBrowserAudioTests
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
        using TaskMemory format = TaskMemory.Format(rate, 2, bits, floating);
        bool mixable = shareMode == 0 && rate == 48000 && (bits == 16 || (bits == 32 && floating));

        int status = client.Initialize(shareMode, EventCallback, 400_000, 0, format.Address, 0);

        Assert.Equal(mixable ? expectedStatus : UnsupportedFormat, status);
        Assert.Equal(mixable ? 0 : UnsupportedFormat, client.IsFormatSupported(shareMode, format.Address, 0));
    }

    [Fact]
    public void InitializeOnlyOnceAndNotWithoutAFormat()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Assert.Equal(UnsupportedFormat, client.Initialize(0, EventCallback, 400_000, 0, 0, 0));
        Initialize(client, 2, 400_000);
        Assert.Equal(AlreadyInitialized, client.Initialize(0, EventCallback, 400_000, 0, 0, 0));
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
        Assert.Equal(NotInitialized, client.GetBufferSize(out size));
        Initialize(client, 2, duration);
        Assert.Equal(0, client.GetBufferSize(out size));
        Assert.Equal(frames, size);
    }

    [Fact]
    public void TheClientReportsTheMixersFormatAndFixedTiming()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Assert.Equal(0, client.GetMixFormat(out nint mix));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), ComNative.ReadFormat(mix));
        ComNative.Com.FreeTaskMemory(mix);

        using TaskMemory period = TaskMemory.Zeroed(sizeof(long));
        using TaskMemory minimum = TaskMemory.Zeroed(sizeof(long));
        using TaskMemory closest = TaskMemory.Of(BitConverter.GetBytes(1L));
        Assert.Equal(0, client.GetStreamLatency(out long latency));
        Assert.Equal(0, client.GetDevicePeriod(period.Address, minimum.Address));
        Assert.Equal(0, client.GetDevicePeriod(0, 0));
        Assert.Equal(0, client.GetFrequency(out ulong frequency));
        Assert.Equal(0, client.GetCharacteristics(out uint characteristics));
        Assert.Equal((100_000L, 100_000L, 30_000L, 48000ul, 0u), (latency, period.Read<long>(), minimum.Read<long>(), frequency, characteristics));
        Assert.Equal(UnsupportedFormat, client.IsFormatSupported(0, 0, closest.Address));
        Assert.Equal(0, closest.Read<nint>());
    }

    [Fact]
    public void BuffersAreRefusedBeforeInitializeAndBeyondTheirSize()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        Assert.Equal(NotInitialized, client.GetBuffer(10, out nint data));
        Assert.Equal(0, data);
        Initialize(client, 2, 400_000);
        Assert.Equal(BufferTooLarge, client.GetBuffer(1921, out data));
        Assert.Equal(InvalidSize, client.ReleaseBuffer(1921, 0));
        Assert.Equal(0, client.GetBuffer(1920, out data));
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
    public void ChromiumsCallsThroughEveryClientRenderAndClockSlotReachTheClient()
    {
        // Chromium holds the client only as COM pointers and calls it through their vtables: each IAudioClient,
        // IAudioRenderClient and IAudioClock slot is called here through them, through a stream's whole life.
        using var managed = new WasapiRedirectedClient(_clock, "endpoint");
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        IAudioClient client = ThroughCom<IAudioClient>(managed);
        Assert.Equal(0, client.GetService(typeof(IAudioRenderClient).GUID, out nint renderPointer));
        Assert.Equal(0, client.GetService(typeof(IAudioClock).GUID, out nint clockPointer));
        IAudioRenderClient render = ComNative.Take<IAudioRenderClient>(renderPointer);
        IAudioClock audioClock = ComNative.Take<IAudioClock>(clockPointer);

        InitializeThroughCom(client, audioClock, signal.SafeWaitHandle.DangerousGetHandle());

        // Chromium fills the buffer, starts the stream and reads the clock as the mixer plays it.
        Assert.Equal(0, render.GetBuffer(1920, out nint data));
        ComNative.Com.Borrow<float>(data, 3840).Fill(0.25f);
        Assert.Equal(0, render.ReleaseBuffer(1920, 0));
        Assert.Equal(0, client.Start());
        Assert.All(Mix(managed, 1440), sample => Assert.Equal(0.25f, sample));
        Assert.True(signal.WaitOne(0));
        Assert.Equal(0, client.GetCurrentPadding(out uint padding));
        using TaskMemory counter = TaskMemory.Zeroed(sizeof(ulong));
        Assert.Equal(0, audioClock.GetPosition(out ulong position, counter.Address));
        Assert.Equal((480u, 1440ul), (padding, position));
        Assert.True(counter.Read<ulong>() > 0);

        // Stop holds the position and mixes nothing more; Reset discards the queue and returns the position to 0, as
        // WASAPI documents, so Chromium's next Start counts from 0.
        Assert.Equal(0, client.Stop());
        Assert.All(Mix(managed, 480), sample => Assert.Equal(0f, sample));
        Assert.False(signal.WaitOne(0));
        Assert.Equal(0, audioClock.GetPosition(out position, 0));
        Assert.Equal(1440ul, position);
        Assert.Equal(0, client.Reset());
        Assert.Equal(0, audioClock.GetPosition(out position, 0));
        Assert.Equal(0, client.GetCurrentPadding(out padding));
        Assert.Equal((0ul, 0u), (position, padding));
    }

    [Fact]
    public void SixteenBitAndMonoStreamsBecomeFloatStereo()
    {
        using var client = new WasapiRedirectedClient(_clock, "endpoint");
        using TaskMemory format = TaskMemory.Format(48000, 1, 16, floating: false);
        Assert.Equal(0, client.Initialize(0, EventCallback, 400_000, 0, format.Address, 0));
        Assert.Equal(0, client.GetBuffer(1920, out nint data));
        ComNative.Com.Borrow<short>(data, 1920).Fill(16384);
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
        Assert.Equal(0, client.GetBuffer(1920, out nint data));
        ComNative.Com.Borrow<float>(data, 3840).Fill(0.75f);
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
        Assert.Equal(0, client.GetService(render, out nint service));
        Assert.NotEqual(0, service);
        _ = ComNative.Com.Release(service);
        Assert.Equal(0, client.GetService(clock, out service));
        Assert.NotEqual(0, service);
        _ = ComNative.Com.Release(service);
        Assert.Equal(ComNative.NoInterface, client.GetService(volume, out service));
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
            try
            {
                Initialize(client, 2, 400_000);
                Assert.Equal(1, core.RegisteredSources);
                Assert.Equal(0, client.Start());
                Write(client, 1920, 0.125f);

                float[] left = new float[480];
                float[] right = new float[480];
                core.RenderCycle(left, right, 0);
                Assert.All(left, sample => Assert.Equal(0.125f, sample));
            }
            finally
            {
                client.Dispose();
            }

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

        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(0, 0, out nint device));
        IMMDevice wrapped = ComNative.Com.Wrap<IMMDevice>(device);

        Assert.Equal("{render}", Id(wrapped));
        AssertDeniceClient(wrapped);
        Assert.Equal(0, real.Activations);

        // Every other interface is the real device's.
        Guid other = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        Assert.Equal(ComNative.NoInterface, wrapped.Activate(other, ComNative.AllContexts, 0, out _));
        Assert.Equal(1, real.Activations);
        Assert.Equal(0, wrapped.GetState(out uint state));
        Assert.Equal(1u, state);
        Assert.Equal(ComNative.NotImplemented, wrapped.OpenPropertyStore(0, out _));

        // The wrapper is a render endpoint.
        nint endpoint = ComNative.Com.QueryInterface(device, typeof(IMMEndpoint).GUID);
        Assert.NotEqual(0, endpoint);
        Assert.Equal(0, ComNative.Com.Wrap<IMMEndpoint>(endpoint).GetDataFlow(out int flow));
        Assert.Equal(0, flow);
        _ = ComNative.Com.Release(endpoint);
        _ = ComNative.Com.Release(device);
    }

    [Fact]
    public void ACaptureDefaultEndpointStaysReal()
    {
        var real = new FakeEndpoint("{capture}", 1);
        var redirecting = new RedirectingEnumerator(new FakeEnumerator { Default = _ => real }, _clock);

        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(1, 0, out nint device));
        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(real, managed);
        _ = ComNative.Com.Release(device);
    }

    [Fact]
    public void WithNoDefaultRenderEndpointTheNormalBuildReportsNone()
    {
        var redirecting = new RedirectingEnumerator(new FakeEnumerator(), _clock);
        int status = redirecting.GetDefaultAudioEndpoint(0, 0, out nint device);
        Assert.Equal(ComNative.NotFound, status);
        Assert.Equal(0, device);
    }

    [Fact]
    public void AnExplicitRenderDeviceIsWrappedAndACaptureDeviceIsNot()
    {
        var enumerator = new FakeEnumerator();
        var speakers = new FakeEndpoint("{speakers}", 0);
        var microphone = new FakeEndpoint("{microphone}", 1);
        enumerator.Add("{speakers}", speakers);
        enumerator.Add("{microphone}", microphone);

        // Chromium calls the enumerator through its COM vtable, as every call here does.
        IMMDeviceEnumerator redirecting = ThroughCom<IMMDeviceEnumerator>(new RedirectingEnumerator(enumerator, _clock));
        nint device;

        using (TaskMemory id = TaskMemory.Text("{speakers}"))
        {
            Assert.Equal(0, redirecting.GetDevice(id.Address, out device));
        }

        IMMDevice wrapped = ComNative.Com.Wrap<IMMDevice>(device);
        _ = ComNative.Com.Release(device);
        Assert.Equal("{speakers}", Id(wrapped));
        AssertDeniceClient(wrapped);
        Assert.Equal(0, speakers.Activations);

        using (TaskMemory id = TaskMemory.Text("{microphone}"))
        {
            Assert.Equal(0, redirecting.GetDevice(id.Address, out device));
        }

        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(microphone, managed);
        _ = ComNative.Com.Release(device);

        using (TaskMemory id = TaskMemory.Text("{missing}"))
        {
            Assert.Equal(ComNative.NotFound, redirecting.GetDevice(id.Address, out device));
        }
    }

    [Fact]
    public void EnumerationAndNotificationsGoToTheRealEnumerator()
    {
        var enumerator = new FakeEnumerator { EnumStatus = ComNative.NotImplemented };
        IMMDeviceEnumerator redirecting = ThroughCom<IMMDeviceEnumerator>(new RedirectingEnumerator(enumerator, _clock));
        int status = redirecting.EnumAudioEndpoints(1, 1, out _);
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
            Assert.Equal(0, WindowsAudioRedirection.Create(context, WindowsAudioRedirection.DeviceEnumerator, 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint instance));
            Assert.True(ComWrappers.TryGetObject(instance, out object? managed));
            Assert.IsType<RedirectingEnumerator>(managed);
            _ = ComNative.Com.Release(instance);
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
            Guid unknown = new("00000000-0000-0000-C000-000000000046");

            Assert.Equal(0, WindowsAudioRedirection.Create(context, WindowsAudioRedirection.SpVoice, 0, ComNative.AllContexts, unknown, out nint voice));
            Assert.NotEqual(0, voice);
            Assert.False(ComWrappers.TryGetObject(voice, out _));
            _ = ComNative.Com.Release(voice);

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

            Assert.Equal(0, WindowsAudioRedirection.Create(context, globalInterfaceTable, 0, ComNative.AllContexts, unknown, out nint instance));
            Assert.False(ComWrappers.TryGetObject(instance, out _));
            _ = ComNative.Com.Release(instance);
            Assert.Equal(unchecked((int)0x80040154), WindowsAudioRedirection.Create(context, unregistered, 0, ComNative.AllContexts, unknown, out instance));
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

        // SAPI calls the stream through its COM vtable (ISpStreamFormat over IStream over ISequentialStream), so every
        // call here goes through it: a slot out of order would reach the wrong method.
        ISpStreamFormat stream = ThroughCom<ISpStreamFormat>(new SapiOutputStream(core, _clock));
        Assert.Equal(0, stream.GetFormat(out Guid formatId, out nint format));
        Assert.Equal(new Guid("C31ADBAE-527F-4ff5-A230-F62BB61FF70C"), formatId);
        Assert.Equal(new WaveFormat(0xFFFE, 1, 48000, 16, false), ComNative.ReadFormat(format));
        ComNative.Com.FreeTaskMemory(format);

        short[] speech = Enumerable.Repeat((short)8192, 480).ToArray();
        using TaskMemory data = TaskMemory.Of(MemoryMarshal.AsBytes(speech.AsSpan()));
        using TaskMemory written = TaskMemory.Zeroed(sizeof(uint));
        Assert.Equal(0, stream.Write(data.Address, 960, written.Address));

        Assert.Equal(960u, written.Read<uint>());
        Assert.Equal(480, core.SpeechFramesQueued);
        float[] left = new float[480];
        float[] right = new float[480];
        core.RenderCycle(left, right, 0);
        Assert.All(left, sample => Assert.Equal(0.25f, sample));
        Assert.All(right, sample => Assert.Equal(0.25f, sample));
        Assert.Equal(480, core.SpeechFramesMixed);

        using TaskMemory position = TaskMemory.Zeroed(sizeof(ulong));
        Assert.Equal(0, stream.Seek(0, 1, position.Address));
        Assert.Equal(960ul, position.Read<ulong>());
        Assert.Equal(ComNative.NotImplemented, stream.Seek(4, 0, 0));
        using TaskMemory statistics = TaskMemory.Zeroed(80);
        Assert.Equal(0, stream.Stat(statistics.Address, 0));
        Assert.Equal(960ul, BinaryPrimitives.ReadUInt64LittleEndian(statistics.Bytes[8..]));
        Assert.Equal(ComNative.NotImplemented, stream.Clone(out nint clone));
        Assert.Equal(0, clone);
        Assert.Equal(ComNative.NotImplemented, stream.Read(0, 0, 0));
        Assert.Equal(0, stream.SetSize(0));
        Assert.Equal(0, stream.Commit(0));
        Assert.Equal(ComNative.NotImplemented, stream.Revert());
        Assert.Equal(ComNative.NotImplemented, stream.CopyTo(0, 0, 0, 0));
        Assert.Equal(ComNative.NotImplemented, stream.LockRegion(0, 0, 0));
        Assert.Equal(ComNative.NotImplemented, stream.UnlockRegion(0, 0, 0));
    }

    [Fact]
    public void WaveOutStreamsJoinTheMixerAndNeverReachADevice()
    {
        var core = new MixerCore();
        core.UseClock(_clock);
        var waveOut = new WaveOutRedirection(new RedirectionContext(core, _clock));
        _ = WaveOutHooks.Shared.Hook(waveOut);
        using var completion = new EventWaitHandle(false, EventResetMode.AutoReset);
        short[] samples = Enumerable.Repeat((short)-16384, 1920 * 2).ToArray();
        using TaskMemory data = TaskMemory.Of(MemoryMarshal.AsBytes(samples.AsSpan()));
        using TaskMemory header = TaskMemory.Zeroed(48);
        BinaryPrimitives.WriteInt64LittleEndian(header.Bytes, data.Address);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Bytes[8..], (uint)(samples.Length * 2));

        Assert.Equal(1u, waveOut.DeviceCount());
        Assert.Equal(0u, OpenWaveOut(48000, 0, 0x1, out _));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(0u, OpenWaveOut(48000, completion.SafeWaitHandle.DangerousGetHandle(), 0x50000, out nint handle));
        Assert.Equal(1, core.RegisteredSources);
        Assert.Equal(0u, WaveOutHooks.PrepareCall(header.Address, prepared: true));
        Assert.Equal(2u, HeaderFlags(header));
        Assert.Equal(0u, WaveOutHooks.WriteCall(handle, header.Address));

        // Written means done: the header is marked done and Chromium's event is signalled.
        Assert.Equal(3u, HeaderFlags(header));
        Assert.True(completion.WaitOne(0));
        AssertCycle(core, -0.5f);

        // Paused, nothing is mixed; restarted, the stream continues; reset discards what is queued.
        Assert.Equal(0u, waveOut.Pause(handle));
        AssertCycle(core, 0f);
        Assert.Equal(0u, waveOut.Restart(handle));
        AssertCycle(core, -0.5f);
        Assert.Equal(0u, waveOut.Reset(handle));
        AssertCycle(core, 0f);

        Assert.Equal(0u, WaveOutHooks.PrepareCall(header.Address, prepared: false));
        Assert.Equal(1u, HeaderFlags(header));
        Assert.Equal(0u, waveOut.Close(handle));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(5u, WaveOutHooks.WriteCall(handle, header.Address));
        Assert.Null(core.Failure);
    }

    [Fact]
    public void AWaveOutFormatTheMixerCannotTakeIsRefusedAndReported()
    {
        var core = new MixerCore();
        _ = WaveOutHooks.Shared.Hook(new WaveOutRedirection(new RedirectionContext(core, _clock)));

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
            nint current = ComNative.Com.Borrow<nint>(slot, 1)[0];
            Assert.Equal(current, ole32.Patch(key, current));
            Assert.Equal(current, ComNative.Com.Borrow<nint>(slot, 1)[0]);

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
        var render = new ConstantRender(0.25f, -0.5f);
        using var output = new WasapiMixerOutput(() => enumerator);

        output.Start(render, _clock);

        Assert.True(output.Cycles > 0);
        Assert.Equal("The browser audio output has already started.", Assert.Throws<InvalidOperationException>(() => output.Start(render, _clock)).Message);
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
        Assert.Null(render.Failures.First);

        // A second Stop changes nothing.
        output.Stop();
        Assert.Equal(1, enumerator.Unregistered);
    }

    [Fact]
    public void AFullDeviceBufferIsWaitedOnAndPlaybackResumesWhenItDrains()
    {
        // The device stops playing but keeps signalling its period, so every wake finds the buffer full: the output asks
        // for no buffer (more than the free part is AUDCLNT_E_BUFFER_TOO_LARGE, a stream failure that would reopen it)
        // and reports nothing, then writes again once the device drains.
        using var client = new FakeAudioClient(_clock);
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput(() => enumerator);
        output.Start(render, _clock);

        client.Stalled = true;
        WaitUntil(() => client.FullPolls >= 3, "the output never woke to a full device buffer");
        int writtenWhileStalled = client.Written.Length;

        client.Stalled = false;
        WaitUntil(() => client.Written.Length > writtenWhileStalled, "the output did not resume once the device drained");
        Assert.Equal(0, output.Reopened);
        Assert.Null(render.Failures.First);
        output.Stop();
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
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput(() => enumerator);
        output.Start(render, _clock);
        IMMNotificationClient notifications = ComNative.Com.Wrap<IMMNotificationClient>(enumerator.Registered);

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
        Assert.Null(render.Failures.First);
        output.Stop();
        foreach (FakeAudioClient client in clients)
        {
            client.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALostEndpointIsReportedOnceAndTheOutputKeepsReopeningTheDefault(bool lostAtPadding)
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
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput(() => enumerator);
        output.Start(render, _clock);

        // The device disappears and, for a while, no default endpoint exists: one failure, then retries.
        Func<int, FakeEndpoint>? factory = enumerator.Default;
        enumerator.Default = null;

        // The stream fails at either call a cycle makes before it writes: GetCurrentPadding or GetBuffer.
        if (lostAtPadding)
        {
            first.PaddingStatus = DeviceInvalidated;
        }
        else
        {
            first.BufferStatus = DeviceInvalidated;
        }

        WaitUntil(() => enumerator.DefaultCalls >= 3, "the output did not retry the default endpoint");
        CallbackFailure lost = Assert.IsType<CallbackFailure>(render.Failures.First);
        Assert.Same(CallbackSites.MixerRender, lost.Site);
        Assert.True(lost.Expected);
        Assert.Contains("lost its render endpoint (the stream failed with 0x88890004)", lost.Message, StringComparison.Ordinal);

        enumerator.Default = factory;
        WaitUntil(() => second.Written.Length > 0, "the output did not resume on the returned endpoint");
        Assert.Same(lost, render.Failures.First);
        output.Stop();
    }

    [Fact]
    public void AnOutputThatCannotOpenTheDefaultEndpointFailsItsStartWithTheCause()
    {
        using var output = new WasapiMixerOutput(() => new FakeEnumerator());
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => output.Start(new ConstantRender(0, 0), _clock));
        Assert.Equal("The Windows audio output could not start on the default render endpoint: IMMDeviceEnumerator::GetDefaultAudioEndpoint failed with 0x80070490.", failure.Message);

        using var client = new FakeAudioClient(_clock) { InitializeStatus = UnsupportedFormat };
        using var refused = new WasapiMixerOutput(() => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) });
        failure = Assert.Throws<InvalidOperationException>(() => refused.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IAudioClient::Initialize failed with 0x88890008.", failure.Message, StringComparison.Ordinal);

        using var noClient = new WasapiMixerOutput(() => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow) });
        failure = Assert.Throws<InvalidOperationException>(() => noClient.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IMMDevice::Activate(IAudioClient) failed with 0x80004002.", failure.Message, StringComparison.Ordinal);

        using var broken = new WasapiMixerOutput(() => throw new InvalidOperationException("no enumerator"));
        failure = Assert.Throws<InvalidOperationException>(() => broken.Start(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("no enumerator", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSystemOutputPlaysOrFailsItsStartWithTheEndpointCause()
    {
        // Hosted runners have no render endpoint; a machine with one plays this silent render briefly.
        var render = new ConstantRender(0, 0);
        using WasapiMixerOutput output = WasapiMixerOutput.Create();
        Exception? failure = Record.Exception(() => output.Start(render, _clock));
        if (failure is null)
        {
            Assert.True(output.Cycles > 0);
            output.Stop();
            Assert.Null(render.Failures.First);
        }
        else
        {
            InvalidOperationException refusal = Assert.IsType<InvalidOperationException>(failure);
            Assert.StartsWith("The Windows audio output could not start on the default render endpoint: ", refusal.Message, StringComparison.Ordinal);
        }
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
        Assert.Throws<ArgumentNullException>(() => WindowsChromiumHost.CreateBrowser(null!));
    }

    [Fact]
    public void TheWindowsBrowserStartsClosedAndItsRedirectionReportsNoOpenStream()
    {
        using var audio = WindowsBrowserAudio.Create(_ => new FakeMixerOutput());
        IPlatformBrowser browser = WindowsChromiumHost.CreateBrowser(audio);

        browser.Pump();
        browser.Shutdown();

        Assert.True(browser.IsClosed);
        Assert.False(browser.IsReady);
        Assert.Equal(0, WindowsBrowserAudioRedirection.Create().OpenStreams);
    }

    /// <summary>Initializes a client in shared, event-driven mode with 48 kHz float frames.</summary>
    /// <param name="client">The client.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="duration">The buffer duration in 100 ns.</param>
    internal static void Initialize(WasapiRedirectedClient client, int channels, long duration)
    {
        using TaskMemory format = TaskMemory.Format(48000, channels, 32, floating: true);
        Assert.Equal(0, client.Initialize(0, EventCallback, duration, 0, format.Address, 0));
    }

    /// <summary>Writes and releases frames of one level, as Chromium does.</summary>
    /// <param name="client">The client.</param>
    /// <param name="frames">The frames.</param>
    /// <param name="level">The level of every sample.</param>
    internal static void Write(WasapiRedirectedClient client, int frames, float level)
    {
        Assert.Equal(0, client.GetBuffer((uint)frames, out nint data));
        ComNative.Com.Borrow<float>(data, frames * 2).Fill(level);
        Assert.Equal(0, client.ReleaseBuffer((uint)frames, 0));
    }

    /// <summary>Mixes the client as the mixer does.</summary>
    /// <param name="client">The client.</param>
    /// <param name="frames">The frames.</param>
    /// <returns>The left channel.</returns>
    internal static float[] Mix(WasapiRedirectedClient client, int frames)
    {
        float[] left = new float[frames];
        float[] right = new float[frames];
        client.MixInto(left, right, 0, 0);
        return left;
    }

    /// <summary>Asks the client's clock for its position, with and without the counter.</summary>
    /// <param name="client">The client.</param>
    /// <param name="counter">Receives the QPC counter reported.</param>
    /// <returns>The position.</returns>
    internal static ulong Position(WasapiRedirectedClient client, out ulong counter)
    {
        using TaskMemory reported = TaskMemory.Zeroed(sizeof(ulong));
        Assert.Equal(0, client.GetPosition(out ulong position, reported.Address));
        Assert.Equal(0, client.GetPosition(out position, 0));
        counter = reported.Read<ulong>();
        return position;
    }

    /// <summary>Asks the client for its padding.</summary>
    /// <param name="client">The client.</param>
    /// <returns>The frames queued.</returns>
    internal static uint Padding(WasapiRedirectedClient client)
    {
        Assert.Equal(0, client.GetCurrentPadding(out uint frames));
        return frames;
    }

    /// <summary>Reads a device's id.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The id.</returns>
    internal static string Id(IMMDevice device)
    {
        Assert.Equal(0, device.GetId(out nint id));
        string text = ComNative.Com.ReadString(id);
        ComNative.Com.FreeTaskMemory(id);
        return text;
    }

    /// <summary>Asserts that a device's IAudioClient is DENICE's redirected client.</summary>
    /// <param name="device">The device.</param>
    internal static void AssertDeniceClient(IMMDevice device)
    {
        Assert.Equal(0, device.Activate(typeof(IAudioClient).GUID, ComNative.AllContexts, 0, out nint client));
        Assert.True(ComWrappers.TryGetObject(client, out object? managed));
        Assert.IsType<WasapiRedirectedClient>(managed);
        _ = ComNative.Com.Release(client);
    }

    // Chromium's setup of a stream through the vtables: the mix format, Initialize in it, the fixed timing, the event.
    private static void InitializeThroughCom(IAudioClient client, IAudioClock audioClock, nint signal)
    {
        Assert.Equal(0, client.GetMixFormat(out nint mix));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), ComNative.ReadFormat(mix));
        Assert.Equal(0, client.IsFormatSupported(0, mix, 0));
        Assert.Equal(0, client.Initialize(0, EventCallback, 400_000, 0, mix, 0));
        ComNative.Com.FreeTaskMemory(mix);
        using TaskMemory period = TaskMemory.Zeroed(sizeof(long));
        using TaskMemory minimum = TaskMemory.Zeroed(sizeof(long));
        Assert.Equal(0, client.GetDevicePeriod(period.Address, minimum.Address));
        Assert.Equal(0, client.GetBufferSize(out uint size));
        Assert.Equal(0, client.GetStreamLatency(out long latency));
        Assert.Equal(0, audioClock.GetFrequency(out ulong frequency));
        Assert.Equal(0, audioClock.GetCharacteristics(out uint characteristics));
        Assert.Equal((100_000L, 30_000L, 1920u, 100_000L, 48000ul, 0u), (period.Read<long>(), minimum.Read<long>(), size, latency, frequency, characteristics));
        Assert.Equal(0, client.SetEventHandle(signal));
    }

    // A managed COM object as its native caller holds it: exposed as the interface and called through its vtable.
    private static T ThroughCom<T>(object managed)
        where T : class => ComNative.Take<T>(ComNative.Com.Expose(managed, typeof(T).GUID));

    private static void WithCom(Action body)
    {
        // The recorder's balanced COM lifetime joins the test thread to the multithreaded apartment.
        using MfNative.Session session = MfNative.OpenSession();
        body();
    }

    private static uint OpenWaveOut(int rate, nint callback, uint flags, out nint handle)
    {
        using TaskMemory format = TaskMemory.Format(rate, 2, 16, floating: false);
        using TaskMemory opened = TaskMemory.Zeroed(sizeof(long));
        uint status = WaveOutHooks.OpenCall(opened.Address, 0, format.Address, callback, flags);
        handle = opened.Read<nint>();
        return status;
    }

    // WAVEHDR's dwFlags.
    private static uint HeaderFlags(TaskMemory header) => BinaryPrimitives.ReadUInt32LittleEndian(header.Bytes[24..]);

    private static void AssertCycle(MixerCore core, float expected)
    {
        float[] left = new float[240];
        float[] right = new float[240];
        core.RenderCycle(left, right, 0);
        Assert.All(left, sample => Assert.Equal(expected, sample));
        Assert.All(right, sample => Assert.Equal(expected, sample));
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

        public ICallbackFailures Failures { get; } = CallbackFailures.Create();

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
