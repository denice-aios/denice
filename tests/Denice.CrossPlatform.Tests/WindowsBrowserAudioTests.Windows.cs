// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Denice.Abstractions.Contracts;
using Denice.Composition;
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
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        using TaskMemory format = TaskMemory.Format(rate, 2, bits, floating);
        bool mixable = shareMode == 0 && rate == 48000 && (bits == 16 || (bits == 32 && floating));

        int status = client.Initialize(shareMode, EventCallback, 400_000, 0, format.Address, 0);

        Assert.Equal(mixable ? expectedStatus : UnsupportedFormat, status);
        Assert.Equal(mixable ? 0 : UnsupportedFormat, client.IsFormatSupported(shareMode, format.Address, 0));
    }

    [Fact]
    public void InitializeOnlyOnceAndNotWithoutAFormat()
    {
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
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
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        uint size;
        Assert.Equal(NotInitialized, client.GetBufferSize(out size));
        Initialize(client, 2, duration);
        Assert.Equal(0, client.GetBufferSize(out size));
        Assert.Equal(frames, size);
    }

    [Fact]
    public void TheClientReportsTheMixersFormatAndFixedTiming()
    {
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        Assert.Equal(0, client.GetMixFormat(out nint mix));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), ServiceLookup.Get<IComShapes>().ReadFormat(mix));
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(mix);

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
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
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
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.SetEventHandle(signal.SafeWaitHandle.DangerousGetHandle()));
        Write(client, 1920, 0.25f);

        float[] left = Mix(480);
        Assert.All(left, sample => Assert.Equal(0f, sample));
        Assert.False(signal.WaitOne(0));
        Assert.Equal(0ul, Position(client, out ulong idleCounter));
        Assert.Equal(0ul, idleCounter);

        Assert.Equal(0, client.Start());
        left = Mix(480);
        Assert.All(left, sample => Assert.Equal(0.25f, sample));
        Assert.True(signal.WaitOne(0));
        Assert.Equal(480ul, Position(client, out ulong counter));
        Assert.True(counter > 0);
        Assert.Equal(1440u, Padding(client));

        // The borrowed handle stays Chromium's: replacing or disposing the client never closes it.
        Assert.Equal(0, client.SetEventHandle(0));
        _ = Mix(480);
        Assert.False(signal.WaitOne(0));
    }

    [Fact]
    public void ChromiumsCallsThroughEveryClientRenderAndClockSlotReachTheClient()
    {
        using TestLayer t = Begin();

        // Chromium holds the client only as COM pointers and calls it through their vtables: each IAudioClient,
        // IAudioRenderClient and IAudioClock slot is called here through them, through a stream's whole life.
        using var managed = new WasapiRedirectedClient("endpoint");
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        IAudioClient client = ThroughCom<IAudioClient>(Com(managed));
        Assert.Equal(0, client.GetService(typeof(IAudioRenderClient).GUID, out nint renderPointer));
        Assert.Equal(0, client.GetService(typeof(IAudioClock).GUID, out nint clockPointer));
        IAudioRenderClient render = ServiceLookup.Get<IComShapes>().Take<IAudioRenderClient>(renderPointer);
        IAudioClock audioClock = ServiceLookup.Get<IComShapes>().Take<IAudioClock>(clockPointer);

        InitializeThroughCom(client, audioClock, signal.SafeWaitHandle.DangerousGetHandle());

        // Chromium fills the buffer, starts the stream and reads the clock as the mixer plays it.
        Assert.Equal(0, render.GetBuffer(1920, out nint data));
        ServiceLookup.Get<IComRuntime>().Borrow<float>(data, 3840).Fill(0.25f);
        Assert.Equal(0, render.ReleaseBuffer(1920, 0));
        Assert.Equal(0, client.Start());
        Assert.All(Mix(1440), sample => Assert.Equal(0.25f, sample));
        Assert.True(signal.WaitOne(0));
        Assert.Equal(0, client.GetCurrentPadding(out uint padding));
        using TaskMemory counter = TaskMemory.Zeroed(sizeof(ulong));
        Assert.Equal(0, audioClock.GetPosition(out ulong position, counter.Address));
        Assert.Equal((480u, 1440ul), (padding, position));
        Assert.True(counter.Read<ulong>() > 0);

        // Stop holds the position and mixes nothing more; Reset discards the queue and returns the position to 0, as
        // WASAPI documents, so Chromium's next Start counts from 0.
        Assert.Equal(0, client.Stop());
        Assert.All(Mix(480), sample => Assert.Equal(0f, sample));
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
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        using TaskMemory format = TaskMemory.Format(48000, 1, 16, floating: false);
        Assert.Equal(0, client.Initialize(0, EventCallback, 400_000, 0, format.Address, 0));
        Assert.Equal(0, client.GetBuffer(1920, out nint data));
        ServiceLookup.Get<IComRuntime>().Borrow<short>(data, 1920).Fill(16384);
        Assert.Equal(0, client.ReleaseBuffer(1920, 0));
        Assert.Equal(0, client.Start());

        float[] left = new float[480];
        float[] right = new float[480];
        ServiceLookup.Get<MixerCore>().RenderCycle(left, right, 0);

        Assert.All(left, sample => Assert.Equal(0.5f, sample));
        Assert.All(right, sample => Assert.Equal(0.5f, sample));
    }

    [Fact]
    public void ASilentReleaseQueuesSilenceThatStillAdvancesTheClock()
    {
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.GetBuffer(1920, out nint data));
        ServiceLookup.Get<IComRuntime>().Borrow<float>(data, 3840).Fill(0.75f);
        Assert.Equal(0, client.ReleaseBuffer(1920, 0x2));
        Assert.Equal(0, client.Start());

        Assert.All(Mix(960), sample => Assert.Equal(0f, sample));
        Assert.Equal(960ul, Position(client, out _));
    }

    [Fact]
    public void AStreamStartsOnlyOnceHalfItsMinimumBufferHasArrived()
    {
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.Start());
        Write(client, 959, 0.5f);
        Assert.All(Mix(240), sample => Assert.Equal(0f, sample));
        Assert.Equal(0ul, Position(client, out _));

        Write(client, 1, 0.5f);
        Assert.All(Mix(240), sample => Assert.Equal(0.5f, sample));
        Assert.Equal(240ul, Position(client, out _));
    }

    [Fact]
    public void TheClientServesItsRenderClientAndClockOnly()
    {
        using TestLayer t = Begin();
        using var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        Guid render = typeof(IAudioRenderClient).GUID;
        Guid clock = typeof(IAudioClock).GUID;
        Guid volume = new("93014887-242D-4068-8A15-CF5E93B90FE3");
        Assert.Equal(0, client.GetService(render, out nint service));
        Assert.NotEqual(0, service);
        _ = ServiceLookup.Get<IComRuntime>().Release(service);
        Assert.Equal(0, client.GetService(clock, out service));
        Assert.NotEqual(0, service);
        _ = ServiceLookup.Get<IComRuntime>().Release(service);
        Assert.Equal(ComNative.NoInterface, client.GetService(volume, out service));
        Assert.Equal(0, service);
    }

    [Fact]
    public void StartJoinsTheMixerAndStopLeavesIt_AsOftenAsChromiumRestartsTheClient()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        try
        {
            Initialize(client, 2, 400_000);
            Assert.Equal(0, core.RegisteredSources);
            Assert.Equal(0, client.Start());
            Assert.Equal(1, core.RegisteredSources);
            Write(client, 1920, 0.125f);

            float[] left = new float[480];
            float[] right = new float[480];
            core.RenderCycle(left, right, 0);
            Assert.All(left, sample => Assert.Equal(0.125f, sample));

            // Chromium pools the stream: stopped, started again on the same client, and stopped again.
            Assert.Equal(0, client.Stop());
            Assert.Equal(0, core.RegisteredSources);
            Assert.Equal(0, client.Start());
            Assert.Equal(1, core.RegisteredSources);
            Assert.Equal(0, client.Stop());
            Assert.Equal(0, core.RegisteredSources);
        }
        finally
        {
            mixer.Dispose();
        }

        Assert.Equal(0, core.RegisteredSources);
    }

    [Fact]
    public void DisposingAStartedClientLeavesTheMixer()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        var mixer = new WasapiRedirectedClient("endpoint");
        RedirectedAudioClient client = Com(mixer);
        Initialize(client, 2, 400_000);
        Assert.Equal(0, client.Start());
        Assert.Equal(1, core.RegisteredSources);

        mixer.Dispose();
        mixer.Dispose();

        Assert.Equal(0, core.RegisteredSources);
    }

    [Fact]
    public void EachRedirectedSource_JoinsTheMixerItself_AndLeavesItInItsOwnDispose()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        var wave = new WaveOutSource(2, 16);
        var client = new RedirectedClientSource();
        try
        {
            wave.Join();
            wave.Join();
            client.Join();
            Assert.Equal(2, core.RegisteredSources);
        }
        finally
        {
            wave.Dispose();
            client.Dispose();
        }

        Assert.Equal(0, core.RegisteredSources);
        wave.Leave();
        client.Leave();
        Assert.Equal(0, core.RegisteredSources);
    }

    [Fact]
    public void TheClientsBufferHandleFreesItsMemory()
    {
        using TestLayer t = Begin();
        TaskMemoryHandle buffer = TaskMemoryHandle.Own(ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(new byte[64]));
        Assert.False(buffer.IsInvalid);
        Assert.NotEqual(0, buffer.Address);

        buffer.Dispose();

        Assert.True(buffer.IsClosed);
    }

    [Fact]
    public void TheDefaultRenderEndpointIsWrappedSoItsClientIsDenices()
    {
        using TestLayer t = Begin();
        var real = new FakeEndpoint("{render}", 0);
        var enumerator = new FakeEnumerator { Default = _ => real };
        var redirecting = new RedirectingEnumerator(enumerator, new CefAudioSink());

        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(0, 0, out nint device));
        IMMDevice wrapped = ServiceLookup.Get<IComRuntime>().Wrap<IMMDevice>(device);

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
        nint endpoint = ServiceLookup.Get<IComRuntime>().QueryInterface(device, typeof(IMMEndpoint).GUID);
        Assert.NotEqual(0, endpoint);
        Assert.Equal(0, ServiceLookup.Get<IComRuntime>().Wrap<IMMEndpoint>(endpoint).GetDataFlow(out int flow));
        Assert.Equal(0, flow);
        _ = ServiceLookup.Get<IComRuntime>().Release(endpoint);
        _ = ServiceLookup.Get<IComRuntime>().Release(device);
    }

    [Fact]
    public void ACaptureDefaultEndpointStaysReal()
    {
        using TestLayer t = Begin();
        var real = new FakeEndpoint("{capture}", 1);
        var redirecting = new RedirectingEnumerator(new FakeEnumerator { Default = _ => real }, new CefAudioSink());

        Assert.Equal(0, redirecting.GetDefaultAudioEndpoint(1, 0, out nint device));
        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(real, managed);
        _ = ServiceLookup.Get<IComRuntime>().Release(device);
    }

    [Fact]
    public void WithNoDefaultRenderEndpointTheNormalBuildReportsNone()
    {
        using TestLayer t = Begin();
        var redirecting = new RedirectingEnumerator(new FakeEnumerator(), new CefAudioSink());
        int status = redirecting.GetDefaultAudioEndpoint(0, 0, out nint device);
        Assert.Equal(ComNative.NotFound, status);
        Assert.Equal(0, device);
    }

    [Fact]
    public void AnExplicitRenderDeviceIsWrappedAndACaptureDeviceIsNot()
    {
        using TestLayer t = Begin();
        var enumerator = new FakeEnumerator();
        var speakers = new FakeEndpoint("{speakers}", 0);
        var microphone = new FakeEndpoint("{microphone}", 1);
        enumerator.Add("{speakers}", speakers);
        enumerator.Add("{microphone}", microphone);

        // Chromium calls the enumerator through its COM vtable, as every call here does.
        IMMDeviceEnumerator redirecting = ThroughCom<IMMDeviceEnumerator>(new RedirectingEnumerator(enumerator, new CefAudioSink()));
        nint device;

        using (TaskMemory id = TaskMemory.Text("{speakers}"))
        {
            Assert.Equal(0, redirecting.GetDevice(id.Address, out device));
        }

        IMMDevice wrapped = ServiceLookup.Get<IComRuntime>().Wrap<IMMDevice>(device);
        _ = ServiceLookup.Get<IComRuntime>().Release(device);
        Assert.Equal("{speakers}", Id(wrapped));
        AssertDeniceClient(wrapped);
        Assert.Equal(0, speakers.Activations);

        using (TaskMemory id = TaskMemory.Text("{microphone}"))
        {
            Assert.Equal(0, redirecting.GetDevice(id.Address, out device));
        }

        Assert.True(ComWrappers.TryGetObject(device, out object? managed));
        Assert.Same(microphone, managed);
        _ = ServiceLookup.Get<IComRuntime>().Release(device);

        using (TaskMemory id = TaskMemory.Text("{missing}"))
        {
            Assert.Equal(ComNative.NotFound, redirecting.GetDevice(id.Address, out device));
        }
    }

    [Fact]
    public void EnumerationAndNotificationsGoToTheRealEnumerator()
    {
        using TestLayer t = Begin();
        var enumerator = new FakeEnumerator { EnumStatus = ComNative.NotImplemented };
        IMMDeviceEnumerator redirecting = ThroughCom<IMMDeviceEnumerator>(new RedirectingEnumerator(enumerator, new CefAudioSink()));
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
        using TestLayer t = Begin();
        WithCom(() =>
        {
            MixerCore core = ServiceLookup.Get<MixerCore>();
            Assert.Equal(0, Activation().CreateInstance(ComNative.DeviceEnumerator, 0, ComNative.AllContexts, typeof(IMMDeviceEnumerator).GUID, out nint instance));
            Assert.True(ComWrappers.TryGetObject(instance, out object? managed));
            Assert.IsType<RedirectingEnumerator>(managed);
            _ = ServiceLookup.Get<IComRuntime>().Release(instance);
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void LibcefsSapiVoiceSpeaksIntoTheMixer()
    {
        using TestLayer t = Begin();
        WithCom(() =>
        {
            MixerCore core = ServiceLookup.Get<MixerCore>();
            Guid unknown = new("00000000-0000-0000-C000-000000000046");

            Assert.Equal(0, Activation().CreateInstance(ComNative.SpVoice, 0, ComNative.AllContexts, unknown, out nint voice));
            Assert.NotEqual(0, voice);
            Assert.False(ComWrappers.TryGetObject(voice, out _));
            _ = ServiceLookup.Get<IComRuntime>().Release(voice);

            // ISpVoice::SetOutput accepted DENICE's 48 kHz 16-bit mono stream; a refusal would be the mixer's failure.
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void EveryOtherClassIsCreatedUnchanged()
    {
        using TestLayer t = Begin();
        WithCom(() =>
        {
            MixerCore core = ServiceLookup.Get<MixerCore>();
            Guid globalInterfaceTable = new("00000323-0000-0000-C000-000000000046");
            Guid unregistered = new("D3B1C1A0-1E5B-4F3A-9C77-0DE41CE00001");
            Guid unknown = new("00000000-0000-0000-C000-000000000046");

            Assert.Equal(0, Activation().CreateInstance(globalInterfaceTable, 0, ComNative.AllContexts, unknown, out nint instance));
            Assert.False(ComWrappers.TryGetObject(instance, out _));
            _ = ServiceLookup.Get<IComRuntime>().Release(instance);
            Assert.Equal(unchecked((int)0x80040154), Activation().CreateInstance(unregistered, 0, ComNative.AllContexts, unknown, out instance));
            Assert.Null(core.Failure);
        });
    }

    [Fact]
    public void AClassObjectRequestForARedirectedClassIsReported()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();

        Activation().OnClassObject(new Guid("00000323-0000-0000-C000-000000000046"));
        Assert.Null(core.Failure);
        Activation().OnClassObject(ComNative.DeviceEnumerator);
        Assert.Contains("CoGetClassObject", core.Failure, StringComparison.Ordinal);
        Assert.Contains("outside the mix", core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void PageSpeechIsQueuedAtTheMixerRateAndPlayedOnBothChannels()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();

        // SAPI calls the stream through its COM vtable (ISpStreamFormat over IStream over ISequentialStream), so every
        // call here goes through it: a slot out of order would reach the wrong method.
        ISpStreamFormat stream = ThroughCom<ISpStreamFormat>(new SapiOutputStream(new CefAudioSink()));
        Assert.Equal(0, stream.GetFormat(out Guid formatId, out nint format));
        Assert.Equal(new Guid("C31ADBAE-527F-4ff5-A230-F62BB61FF70C"), formatId);
        Assert.Equal(new WaveFormat(0xFFFE, 1, 48000, 16, false), ServiceLookup.Get<IComShapes>().ReadFormat(format));
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(format);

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
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        var waveOut = new WaveOutRedirection();
        var streams = new WaveOutStreams(waveOut);
        using var completion = new EventWaitHandle(false, EventResetMode.AutoReset);
        short[] samples = Enumerable.Repeat((short)-16384, 1920 * 2).ToArray();
        using TaskMemory data = TaskMemory.Of(MemoryMarshal.AsBytes(samples.AsSpan()));
        using TaskMemory header = TaskMemory.Zeroed(48);
        BinaryPrimitives.WriteInt64LittleEndian(header.Bytes, data.Address);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Bytes[8..], (uint)(samples.Length * 2));

        Assert.Equal(1u, waveOut.DeviceCount());
        Assert.Equal(0u, OpenWaveOut(streams, 48000, 0, 0x1, out _));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(0u, OpenWaveOut(streams, 48000, completion.SafeWaitHandle.DangerousGetHandle(), 0x50000, out nint handle));
        Assert.Equal(1, core.RegisteredSources);
        Assert.Equal(0u, WaveOutHooks.PrepareCall(header.Address, prepared: true));
        Assert.Equal(2u, HeaderFlags(header));
        Assert.Equal(0u, WaveOutHooks.WriteCall(streams, handle, header.Address));

        // Written means done: the header is marked done and Chromium's event is signalled.
        Assert.Equal(3u, HeaderFlags(header));
        Assert.True(completion.WaitOne(0));
        AssertCycle(core, -0.5f);

        // Paused, nothing is mixed; restarted, the stream continues; reset discards what is queued.
        Assert.Equal(0u, WaveOutHooks.ControlCall(streams, handle, (target, stream) => target.Pause(stream)));
        AssertCycle(core, 0f);
        Assert.Equal(0u, WaveOutHooks.ControlCall(streams, handle, (target, stream) => target.Restart(stream)));
        AssertCycle(core, -0.5f);
        Assert.Equal(0u, WaveOutHooks.ControlCall(streams, handle, (target, stream) => target.Reset(stream)));
        AssertCycle(core, 0f);

        Assert.Equal(0u, WaveOutHooks.PrepareCall(header.Address, prepared: false));
        Assert.Equal(1u, HeaderFlags(header));
        Assert.Equal(0u, WaveOutHooks.CloseCall(streams, handle));
        Assert.Equal(0, core.RegisteredSources);
        Assert.Equal(5u, WaveOutHooks.WriteCall(streams, handle, header.Address));
        Assert.Null(core.Failure);
    }

    [Fact]
    public void AWaveOutClose_RecordsAFailureLeavingTheMixer_AndNeverThrowsIntoChromium()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        t.Use<IMixer>(new LeaveFailingMixer(core));
        var streams = new WaveOutStreams(new WaveOutRedirection());
        Assert.Equal(0u, OpenWaveOut(streams, 48000, 0, 0, out nint handle));
        Assert.Equal(1, core.RegisteredSources);

        Assert.Equal(0u, WaveOutHooks.CloseCall(streams, handle));

        Assert.Contains(LeaveFailingMixer.Failure, core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void AWaveOutFormatTheMixerCannotTakeIsRefusedAndReported()
    {
        using TestLayer t = Begin();
        MixerCore core = ServiceLookup.Get<MixerCore>();

        Assert.Equal(32u, OpenWaveOut(new WaveOutStreams(new WaveOutRedirection()), 44100, 0, 0, out nint handle));

        Assert.Equal(0, handle);
        Assert.Equal(0, core.RegisteredSources);
        Assert.Contains("44100 Hz", core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportSlotsOfALoadedModuleAreFoundAndPatchedInPlace()
    {
        using TestLayer t = Begin();
        WithCom(() =>
        {
            PeImports ole32 = PeImports.Find("ole32.dll", new CefAudioSink());
            Assert.NotEqual(0, ole32.Module);
            Assert.True(ole32.Size > 0);
            string key = ole32.Keys.First(name => !name.StartsWith(PeImportTable.DelayPrefix, StringComparison.Ordinal));
            nint slot = ole32.Slot(key);
            Assert.InRange(slot, ole32.Module, ole32.Module + (nint)ole32.Size - 1);

            // Patching a slot with the value it already holds proves the write path and changes nothing.
            nint current = ServiceLookup.Get<IComRuntime>().Borrow<nint>(slot, 1)[0];
            Assert.Equal(current, ole32.Patch(key, current));
            Assert.Equal(current, ServiceLookup.Get<IComRuntime>().Borrow<nint>(slot, 1)[0]);

            Assert.Equal(0, ole32.Slot("ole32.dll!NoSuchImport"));
            Assert.Equal("libcef.dll has no import slot ole32.dll!NoSuchImport.", Assert.Throws<InvalidOperationException>(() => ole32.Patch("ole32.dll!NoSuchImport", 0)).Message);
        });

        Assert.Equal("denice-not-loaded.dll is not loaded.", Assert.Throws<InvalidOperationException>(() => PeImports.Find("denice-not-loaded.dll", new CefAudioSink())).Message);
    }

    [Fact]
    public void ABorrowedEventIsSignalledButNeverClosed()
    {
        using TestLayer t = Begin();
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
        Assert.Equal(expected, RenderEndpoint.FreeFrames(buffer, padding));
    }

    [Fact]
    public void PlanarCyclesInterleaveIntoTheEndpointsStereoBuffer()
    {
        float[] stereo = new float[6];
        RenderEndpoint.Interleave([1f, 2f, 3f], [-1f, -2f, -3f], stereo);
        Assert.Equal(new[] { 1f, -1f, 2f, -2f, 3f, -3f }, stereo);
    }

    [Fact]
    public void ACyclesOutputTimeIsNowPlusWhatIsQueuedAheadOfIt()
    {
        Assert.Equal(2_000_000_000L, WasapiMixerOutput.OutputNanoseconds(20_000_000, 10_000_000, 0));
        Assert.Equal(2_010_000_000L, WasapiMixerOutput.OutputNanoseconds(20_000_000, 10_000_000, 480));
    }

    [Fact]
    public void ACyclesPlacementFollowsTheFramesWrittenWhileAnyAreQueued_AndStartsAgainAtItsStampWhenNoneWere()
    {
        using var output = new WasapiMixerOutput();
        Assert.Equal(1_000_000_000L, output.Placement(1_000_000_000L, 0, 240));

        // The next fill's stamp is 480 frames (10 ms) later than the frames written, with 240 still queued: the device played
        // them in order, so the cycle follows the one before it.
        Assert.Equal(1_005_000_000L, output.Placement(1_015_000_000L, 240, 240));
        Assert.Equal(1_010_000_000L, output.Placement(1_005_000_000L, 240, 240));

        // A fill that found nothing queued may follow silence the device played: it starts again at its own stamp.
        Assert.Equal(1_050_000_000L, output.Placement(1_050_000_000L, 0, 240));
        Assert.Equal(1_055_000_000L, output.Placement(1_070_000_000L, 240, 240));
    }

    [Fact]
    public void TheOutputPlaysTheDefaultEndpointInSharedEventDrivenAutoConvertedMode()
    {
        using TestLayer t = Begin();
        using var client = new FakeAudioClient(_clock);
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        var render = new ConstantRender(0.25f, -0.5f);
        using var output = new WasapiMixerOutput();

        output.Open(render, _clock);

        Assert.True(output.Cycles > 0);
        Assert.Equal("The browser audio output has already started.", Assert.Throws<InvalidOperationException>(() => output.Open(render, _clock)).Message);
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
        output.Close();
        Assert.False(client.IsStarted);
        Assert.Equal(0, enumerator.Registered);
        Assert.Equal(1, enumerator.Unregistered);
        Assert.Null(render.Failures.First);

        // A second Stop changes nothing.
        output.Close();
        Assert.Equal(1, enumerator.Unregistered);
    }

    [Fact]
    public void AFullDeviceBufferIsWaitedOnAndPlaybackResumesWhenItDrains()
    {
        using TestLayer t = Begin();

        // The device stops playing but keeps signalling its period, so every wake finds the buffer full: the output asks
        // for no buffer (more than the free part is AUDCLNT_E_BUFFER_TOO_LARGE, a stream failure that would reopen it)
        // and reports nothing, then writes again once the device drains.
        using var client = new FakeAudioClient(_clock);
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput();
        output.Open(render, _clock);

        client.Stalled = true;
        WaitUntil(() => client.FullPolls >= 3, "the output never woke to a full device buffer");
        int writtenWhileStalled = client.Written.Length;

        client.Stalled = false;
        WaitUntil(() => client.Written.Length > writtenWhileStalled, "the output did not resume once the device drained");
        Assert.Equal(0, output.Reopened);
        Assert.Null(render.Failures.First);
        output.Close();
    }

    [Fact]
    public void TheOutputReopensOnANewDefaultRenderEndpoint()
    {
        using TestLayer t = Begin();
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
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput();
        output.Open(render, _clock);
        IMMNotificationClient notifications = ServiceLookup.Get<IComRuntime>().Wrap<IMMNotificationClient>(enumerator.Registered);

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
        output.Close();
        foreach (FakeAudioClient client in clients)
        {
            client.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RenamedFrom("Denice.CrossPlatform.Tests.WindowsBrowserAudioTests.ALostEndpointIsReportedOnceAndTheOutputKeepsReopeningTheDefault")]
    public void ALostEndpointIsReportedOnceForEachOutage_AndTheOutputKeepsReopeningTheDefault_AndOnlyWritesItTookAreAccepted(bool lostAtPadding)
    {
        using TestLayer t = Begin();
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
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        var render = new ConstantRender(0.5f, 0.5f);
        using var output = new WasapiMixerOutput();
        output.Open(render, _clock);
        WaitUntil(() => output.AcceptedFrames > 0, "the first endpoint took no frames");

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
        long acceptedWhileLost = output.AcceptedFrames;
        WaitUntil(() => enumerator.DefaultCalls >= 5, "the output stopped retrying the default endpoint");
        Assert.Equal(acceptedWhileLost, output.AcceptedFrames);
        CallbackFailure lost = Assert.IsType<CallbackFailure>(render.Failures.First);
        Assert.Same(CallbackSites.MixerRender, lost.Site);
        Assert.True(lost.Expected);
        Assert.Contains("lost its render endpoint (the stream failed with 0x88890004)", lost.Message, StringComparison.Ordinal);

        // The endpoint returns: the reopened stream's own writes, not the reopening, are accepted frames.
        enumerator.Default = factory;
        WaitUntil(() => second.Written.Length > 0, "the output did not resume on the returned endpoint");
        WaitUntil(() => output.AcceptedFrames > acceptedWhileLost, "the returned endpoint's writes were not accepted");
        Assert.Same(lost, render.Failures.First);

        // Its writes ended the outage, so the next loss is reported again; then the output keeps reopening the endpoint, whose
        // stream fails before it writes, and a reopen alone accepts nothing.
        render.Failures.Reset();
        second.PaddingStatus = DeviceInvalidated;
        WaitUntil(() => render.Failures.First is not null, "the second outage was not reported");
        long acceptedAtSecondLoss = output.AcceptedFrames;
        long reopensAtSecondLoss = output.Reopened;
        WaitUntil(() => output.Reopened >= reopensAtSecondLoss + 2, "the output did not reopen the failing endpoint");
        Assert.Equal(acceptedAtSecondLoss, output.AcceptedFrames);
        output.Close();
    }

    [Fact]
    public void AReopenOnTheSameDeviceClient_StartsItsBufferEmpty_WhateverTheLostStreamLeftQueued()
    {
        using TestLayer t = Begin();

        // One client serves every open, as in the outage test above. The device stops playing, so the buffer stays full, and
        // then the stream is lost: every reopen prefills the new stream's whole buffer, which a new IAudioClient's empty buffer
        // takes, so the lost stream's queued frames never refuse it.
        using var client = new FakeAudioClient(_clock);
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        using var output = new WasapiMixerOutput();
        output.Open(new ConstantRender(0.5f, 0.5f), _clock);
        client.Stalled = true;
        WaitUntil(() => client.FullPolls >= 3, "the output never woke to a full device buffer");
        long reopens = output.Reopened;
        int calls = enumerator.DefaultCalls;

        client.PaddingStatus = DeviceInvalidated;
        WaitUntil(() => enumerator.DefaultCalls >= calls + 3, "the output did not reopen the lost endpoint");
        Assert.True(output.Reopened >= reopens + 2, "a reopen was refused: the new stream's buffer still held the lost stream's queued frames");
        output.Close();
    }

    [Fact]
    public void AnOutputThatCannotOpenTheDefaultEndpointFailsItsStartWithTheCause()
    {
        using TestLayer t = Begin();
        Func<IMMDeviceEnumerator> enumerators = () => new FakeEnumerator();
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerators()));
        using var output = new WasapiMixerOutput();
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => output.Open(new ConstantRender(0, 0), _clock));
        Assert.Equal("The Windows audio output could not start on the default render endpoint: IMMDeviceEnumerator::GetDefaultAudioEndpoint failed with 0x80070490.", failure.Message);

        using var client = new FakeAudioClient(_clock) { InitializeStatus = UnsupportedFormat };
        enumerators = () => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        using var refused = new WasapiMixerOutput();
        failure = Assert.Throws<InvalidOperationException>(() => refused.Open(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IAudioClient::Initialize failed with 0x88890008.", failure.Message, StringComparison.Ordinal);

        enumerators = () => new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow) };
        using var noClient = new WasapiMixerOutput();
        failure = Assert.Throws<InvalidOperationException>(() => noClient.Open(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("IMMDevice::Activate(IAudioClient) failed with 0x80004002.", failure.Message, StringComparison.Ordinal);

        enumerators = () => throw new InvalidOperationException("no enumerator");
        using var broken = new WasapiMixerOutput();
        failure = Assert.Throws<InvalidOperationException>(() => broken.Open(new ConstantRender(0, 0), _clock));
        Assert.EndsWith("no enumerator", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStartThatTimesOutWhileStillOpeningNamesTheStepItWasIn()
    {
        using TestLayer t = Begin();

        // The stream's setup hangs until the output's Close wakes it, after the wait has given up.
        using var client = new FakeAudioClient(_clock) { HoldsOpenUntilWoken = true };
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        using var output = new WasapiMixerOutput();

        string message = await TimedOutStartAsync(output, new ConstantRender(0, 0), () => client.IsHoldingOpen, "the output never reached the stream's setup").ConfigureAwait(true);

        Assert.Equal(
            "The audio output produced no render callback within three seconds: the stream had not opened: opening began 0 ms into the wait and was still opening the stream on the default render endpoint 4000 ms later; reopen attempts: 0 (0 opened); no stream failure recorded.",
            message);
    }

    [Fact]
    public async Task AStartThatTimesOutAfterTheStreamOpenedCountsItsWakesAndFullBuffers()
    {
        using TestLayer t = Begin();

        // The device signals its period but never plays, so every wake finds the silence prefilled at the open still queued.
        using var client = new FakeAudioClient(_clock) { Stalled = true };
        var enumerator = new FakeEnumerator { Default = flow => new FakeEndpoint("{default}", flow, client) };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        using var output = new WasapiMixerOutput();

        string message = await TimedOutStartAsync(output, new ConstantRender(0, 0), () => client.FullPolls >= 3, "the output never woke to a full device buffer").ConfigureAwait(true);

        Match account = Regex.Match(message, @"^The audio output produced no render callback within three seconds: the stream opened: opening began 0 ms into the wait and took 0 ms; wakes from the stream since: (?<wakes>\d+) \((?<full>\d+) with the device buffer full\); reopen attempts: 0 \(0 opened\); no stream failure recorded\.$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
        Assert.True(account.Success, message);
        int full = int.Parse(account.Groups["full"].Value, CultureInfo.InvariantCulture);
        Assert.InRange(full, 3, int.Parse(account.Groups["wakes"].Value, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task AStartThatTimesOutWhileReopeningGivesTheAttemptsAndTheLastStreamFailure()
    {
        using TestLayer t = Begin();

        // The stream fails at its first wake and no default endpoint exists after it, so every reopen fails.
        using var client = new FakeAudioClient(_clock) { PaddingStatus = DeviceInvalidated };
        var enumerator = new FakeEnumerator();
        enumerator.Default = flow =>
        {
            enumerator.Default = null;
            return new FakeEndpoint("{default}", flow, client);
        };
        t.Use<DeviceEnumeratorMaker>(Maker(() => enumerator));
        var render = new ConstantRender(0, 0);
        using var output = new WasapiMixerOutput();

        string message = await TimedOutStartAsync(output, render, () => enumerator.DefaultCalls >= 3, "the output did not retry the default endpoint").ConfigureAwait(true);

        Match account = Regex.Match(message, @"^The audio output produced no render callback within three seconds: the stream opened: opening began 0 ms into the wait and took 0 ms; wakes from the stream since: 1 \(0 with the device buffer full\); reopen attempts: (?<attempts>\d+) \(0 opened\); last stream failure: IMMDeviceEnumerator::GetDefaultAudioEndpoint failed with 0x80070490\.$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, Regex.InfiniteMatchTimeout);
        Assert.True(account.Success, message);
        Assert.True(int.Parse(account.Groups["attempts"].Value, CultureInfo.InvariantCulture) >= 2, message);
        Assert.Contains("lost its render endpoint (the stream failed with 0x88890004)", render.Failures.First?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSystemOutputPlaysOrFailsItsStartWithTheEndpointCause()
    {
        using TestLayer t = Begin();

        // Hosted runners have no render endpoint; a machine with one plays this silent render briefly. The output opens
        // production's system enumerator.
        var render = new ConstantRender(0, 0);
        using var output = new WasapiMixerOutput();
        Exception? failure = Record.Exception(() => output.Open(render, _clock));
        if (failure is null)
        {
            Assert.True(output.Cycles > 0);
            output.Close();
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
        using TestLayer t = Begin();
        using var output = new FakeMixerOutput();
        using var given = new GivenOutput(output);
        t.Use<IMixerOutput>(given);
        using var audio = new BrowserMixer();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        Assert.False(audio.IsStarted);
        Assert.Null(given.Clock);

        audio.Start(_clock);

        Assert.True(audio.IsStarted);
        Assert.Same(_clock, given.Clock);
        Assert.Same(core, given.Render);
        Assert.True(output.Cycles > 0);
        Assert.True(core.Cycles > 0);
        Assert.Equal("The browser audio output has already started.", Assert.Throws<InvalidOperationException>(() => audio.Start(_clock)).Message);

        audio.Dispose();
        Assert.False(audio.IsStarted);
        audio.Dispose();
    }

    [Fact]
    public void AMixerWhoseOutputCannotStartReleasesItAndThrows()
    {
        using TestLayer t = Begin();
        using var output = new ThrowingOutput();
        t.Use<IMixerOutput>(output);
        using var audio = new BrowserMixer();
        Assert.Equal("no device", Assert.Throws<InvalidOperationException>(() => audio.Start(_clock)).Message);
        Assert.True(output.Stopped);
        Assert.False(audio.IsStarted);
        Assert.Throws<ArgumentNullException>(() => audio.Start(null!));
    }

    [Fact]
    public void TheWindowsBrowserStartsClosedAndItsRedirectionReportsNoOpenStream()
    {
        using TestLayer t = Begin();

        // The one browser is made over the registered Windows host and redirection; a fresh one stands for it here, as the
        // process's own may already have run.
        Assert.IsType<WindowsChromiumHost>(ServiceLookup.Get<IChromiumHost>());
        t.Shared<IPlatformBrowser>(_ => new CefPlatformBrowser());
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();

        browser.Pump();
        browser.Shutdown();

        Assert.True(browser.IsClosed);
        Assert.False(browser.IsReady);
        IBrowserAudioRedirection redirection = ServiceLookup.Get<IBrowserAudioRedirection>();
        Assert.IsType<WindowsBrowserAudioRedirection>(redirection);
        Assert.Equal(0, redirection.OpenStreams);
    }

    /// <summary>Makes the COM object Chromium holds over a mixer-side client, as a wrapped render endpoint activates it.</summary>
    /// <param name="mixer">The mixer side, which the test owns and disposes.</param>
    /// <returns>The COM object.</returns>
    internal static RedirectedAudioClient Com(WasapiRedirectedClient mixer) => new(mixer, "endpoint", new CefAudioSink());

    /// <summary>Initializes a client in shared, event-driven mode with 48 kHz float frames.</summary>
    /// <param name="client">The client.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="duration">The buffer duration in 100 ns.</param>
    internal static void Initialize(RedirectedAudioClient client, int channels, long duration)
    {
        using TaskMemory format = TaskMemory.Format(48000, channels, 32, floating: true);
        Assert.Equal(0, client.Initialize(0, EventCallback, duration, 0, format.Address, 0));
    }

    /// <summary>Writes and releases frames of one level, as Chromium does.</summary>
    /// <param name="client">The client.</param>
    /// <param name="frames">The frames.</param>
    /// <param name="level">The level of every sample.</param>
    internal static void Write(RedirectedAudioClient client, int frames, float level)
    {
        Assert.Equal(0, client.GetBuffer((uint)frames, out nint data));
        ServiceLookup.Get<IComRuntime>().Borrow<float>(data, frames * 2).Fill(level);
        Assert.Equal(0, client.ReleaseBuffer((uint)frames, 0));
    }

    /// <summary>
    /// Runs one cycle of the test layer's mixer, which mixes every initialized client as the render thread does.
    /// </summary>
    /// <param name="frames">The frames.</param>
    /// <returns>The left channel.</returns>
    internal static float[] Mix(int frames)
    {
        float[] left = new float[frames];
        float[] right = new float[frames];
        ServiceLookup.Get<MixerCore>().RenderCycle(left, right, 0);
        return left;
    }

    /// <summary>Asks the client's clock for its position, with and without the counter.</summary>
    /// <param name="client">The client.</param>
    /// <param name="counter">Receives the QPC counter reported.</param>
    /// <returns>The position.</returns>
    internal static ulong Position(RedirectedAudioClient client, out ulong counter)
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
    internal static uint Padding(RedirectedAudioClient client)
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
        string text = ServiceLookup.Get<IComRuntime>().ReadString(id);
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(id);
        return text;
    }

    /// <summary>Asserts that a device's IAudioClient is DENICE's redirected client.</summary>
    /// <param name="device">The device.</param>
    internal static void AssertDeniceClient(IMMDevice device)
    {
        Assert.Equal(0, device.Activate(typeof(IAudioClient).GUID, ComNative.AllContexts, 0, out nint client));
        Assert.True(ComWrappers.TryGetObject(client, out object? managed));
        Assert.IsType<RedirectedAudioClient>(managed);
        _ = ServiceLookup.Get<IComRuntime>().Release(client);
    }

    // DENICE's enumerator of the system's endpoints, replaced by a fake that is always created.
    private static DeviceEnumeratorMaker Maker(Func<IMMDeviceEnumerator> make) => (out ComFailure failure) =>
    {
        failure = default;
        return make();
    };

    // libcef.dll's redirected CoCreateInstance and CoGetClassObject, over the production sink.
    private static CefActivation Activation() => new(new CefAudioSink());

    // Chromium's setup of a stream through the vtables: the mix format, Initialize in it, the fixed timing, the event.
    private static void InitializeThroughCom(IAudioClient client, IAudioClock audioClock, nint signal)
    {
        Assert.Equal(0, client.GetMixFormat(out nint mix));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), ServiceLookup.Get<IComShapes>().ReadFormat(mix));
        Assert.Equal(0, client.IsFormatSupported(0, mix, 0));
        Assert.Equal(0, client.Initialize(0, EventCallback, 400_000, 0, mix, 0));
        ServiceLookup.Get<IComRuntime>().FreeTaskMemory(mix);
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
        where T : class => ServiceLookup.Get<IComShapes>().Take<T>(ServiceLookup.Get<IComRuntime>().Expose(managed, typeof(T).GUID));

    private static void WithCom(Action body)
    {
        // The recorder's balanced COM lifetime joins the test thread to the multithreaded apartment.
        using MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        body();
    }

    private static uint OpenWaveOut(WaveOutStreams target, int rate, nint callback, uint flags, out nint handle)
    {
        using TaskMemory format = TaskMemory.Format(rate, 2, 16, floating: false);
        using TaskMemory opened = TaskMemory.Zeroed(sizeof(long));
        uint status = WaveOutHooks.OpenCall(target, opened.Address, 0, format.Address, callback, flags);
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

    // The test's layer over production: the standing-still clock, and a mixer of the test's own that the clients,
    // wave-out streams, speech and redirection report to.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        _ = t.Use<TimeProvider>(_clock).Shared(_ => new MixerCore());
        return t;
    }

    // Starts the output on its own thread, waits while time stands still until the output reaches the state under test
    // and the start's wait has begun, then moves the clock four seconds, past the start's three; returns the start's
    // timeout message. The wait has begun once it puts its first 1 ms poll on the clock (no other wait here is 1 ms): the
    // output's thread can reach the state under test before Open takes the wait's starting time, and a clock moved
    // before that never passes the wait's three seconds.
    private async Task<string> TimedOutStartAsync(WasapiMixerOutput output, IMixerRender render, Func<bool> reached, string notReached)
    {
        Task open = DedicatedThread.Run(() => output.Open(render, _clock));
        WaitUntil(reached, notReached);
        while (await _clock.Waits.ReadAsync().ConfigureAwait(true) != TimeSpan.FromMilliseconds(1))
        {
            // A wait of the fake device or of this test's polls.
        }

        _clock.Time.Advance(TimeSpan.FromSeconds(4));
        return (await Assert.ThrowsAsync<InvalidOperationException>(() => open).ConfigureAwait(true)).Message;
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

        public CallbackFailures Failures { get; } = new();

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
        public long AcceptedFrames => 0;

        internal bool Stopped { get; private set; }

        public void Open(IMixerRender render, TimeProvider clock) => throw new InvalidOperationException("no device");

        public void Close() => Stopped = true;

        public void Dispose()
        {
            // Nothing to release.
        }
    }

    /// <summary>An output that keeps the render and clock it was started with and plays through the fake output.</summary>
    /// <param name="inner">The fake output.</param>
    private sealed class GivenOutput(FakeMixerOutput inner) : IMixerOutput
    {
        public long AcceptedFrames => inner.AcceptedFrames;

        internal IMixerRender? Render { get; private set; }

        internal TimeProvider? Clock { get; private set; }

        public void Open(IMixerRender render, TimeProvider clock)
        {
            Render = render;
            Clock = clock;
            inner.Open(render, clock);
        }

        public void Close() => inner.Close();

        public void Dispose() => inner.Dispose();
    }
}
