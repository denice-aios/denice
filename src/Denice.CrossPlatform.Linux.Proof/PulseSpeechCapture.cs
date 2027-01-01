// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Proof;

/// <summary>
/// Page speech in the Linux redirection proof: a DENICE null sink, denice_speech_&lt;pid&gt;, that a DENICE-private
/// speech-dispatcher plays to (its configuration names the sink in AudioPulseDevice), and a DENICE record stream on that
/// sink's monitor whose 48 kHz mono samples the mixer adds to both channels. Stale denice_speech_* sinks from earlier runs
/// are unloaded first; the sink is unloaded on disposal. SPEECHD_ADDRESS is set in the native environment (IPulseAudio),
/// so Chromium's libspeechd, which reads the native environment, connects to the private daemon. Every libpulse call is
/// IPulseAudio's; the captured fragments arrive as spans.
/// </summary>
internal sealed class PulseSpeechCapture : MixerSource, IPulseStreamReader
{
    private const string SinkPrefix = "denice_speech_";
    private const int OperationRunning = 0;
    private readonly RedirectedRing _ring = new(MixerCore.SampleRate * 2) { PrebufferFrames = 960 };
    private readonly float[] _scratch = new float[MixerCore.SampleRate];
    private readonly List<uint> _modules = [];
    private PulseConnection? _connection;
    private nint _stream;
    private uint _module = uint.MaxValue;
    private long _framesCaptured;
    private long _soundingFrames;
    private volatile bool _armed;
    private long _trimmedFrames;

    /// <summary>Initializes a new instance of the <see cref="PulseSpeechCapture"/> class, with nothing open yet; made
    /// only in <see cref="Registration.Register"/>. <see cref="Start"/> opens it.</summary>
    internal PulseSpeechCapture()
    {
    }

    /// <summary>Gets the null sink's name.</summary>
    internal string Sink { get; private set; } = string.Empty;

    /// <summary>Gets the frames captured from the sink's monitor.</summary>
    internal long FramesCaptured => Interlocked.Read(ref _framesCaptured);

    /// <summary>Gets the captured frames that were not silent.</summary>
    internal long SoundingFrames => Interlocked.Read(ref _soundingFrames);

    /// <summary>Gets the silent captured frames dropped to keep the queue at its target latency.</summary>
    internal long TrimmedFrames => Interlocked.Read(ref _trimmedFrames);

    /// <summary>Gets the frames the mixer took from the capture.</summary>
    internal long FramesMixed => _ring.Mixed;

    private PulseConnection Connection => _connection ?? throw new InvalidOperationException("The speech capture has not started.");

    /// <inheritdoc />
    public void ReadAvailable(nint stream)
    {
        try
        {
            ServiceLookup.Get<IPulseAudio>().StreamDrain(stream, this);
        }
        catch (Exception error) when (ServiceLookup.Get<MixerCore>().Failures.Record(CallbackSites.Redirection, error))
        {
            // Recorded for the main thread: a managed exception must not cross the libpulse callback.
        }
    }

    /// <inheritdoc />
    public void Captured(ReadOnlySpan<byte> data, int bytes)
    {
        int frames = Math.Min(bytes / sizeof(float), _scratch.Length);
        if (data.IsEmpty)
        {
            Array.Clear(_scratch, 0, frames);
        }
        else
        {
            MemoryMarshal.Cast<byte, float>(data)[..frames].CopyTo(_scratch);
        }

        Queue(_scratch.AsSpan(0, frames));
    }

    /// <inheritdoc />
    public override void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        _ = _ring.MixInto(left, right);
        ServiceLookup.Get<ISpeechCaptureObserver>().OnMixed(_ring.Mixed, hostNanoseconds);
    }

    /// <summary>Points libspeechd at the private daemon through the native environment.</summary>
    /// <param name="socketPath">The daemon's unix socket.</param>
    internal static void UseSpeechAddress(string socketPath)
    {
        ServiceLookup.Get<IPulseAudio>().SetEnvironment("SPEECHD_ADDRESS", "unix_socket:" + socketPath);
        ServiceLookup.Get<IAudioTrace>().Note("SPEECHD_ADDRESS=unix_socket:" + socketPath);
    }

    /// <summary>
    /// Loads the speech sink and starts capturing its monitor. The capture callback reports its failures through the
    /// registered mixer core's recorder; the registered <see cref="ISpeechCaptureObserver"/> times the sounding bursts.
    /// </summary>
    /// <param name="processId">This process's id, which names the sink.</param>
    internal void Start(int processId)
    {
        if (_connection is not null)
        {
            throw new InvalidOperationException("The speech capture has already started.");
        }

        _connection = PulseConnection.TryOpen("DENICE browser speech", ServiceLookup.Get<TimeProvider>())
            ?? throw new InvalidOperationException("DENICE could not connect to the PulseAudio-compatible server.");
        Sink = SinkPrefix + processId.ToString(CultureInfo.InvariantCulture);
        _modules.Clear();
        RemoveStaleSinks();
        LoadSink();
        StartMonitor();
    }

    /// <summary>
    /// Starts queuing the monitor's samples for the mixer. Until then they are counted and dropped, so the mix receives no
    /// backlog captured before the source joined it (a full queue of earlier silence measured as a 2.8 s speech lag).
    /// </summary>
    internal void Arm() => _armed = true;

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        // Out of the mix first, so the render thread never reads the capture while it closes.
        base.Dispose(disposing);
        if (disposing)
        {
            Close();
        }
    }

    private void Close()
    {
        if (_connection is null)
        {
            return;
        }

        if (_stream != 0)
        {
            Connection.Locked(() =>
            {
                _ = ServiceLookup.Get<IPulseAudio>().StreamDisconnect(_stream);
                ServiceLookup.Get<IPulseAudio>().StreamUnref(_stream);
            });
            _stream = 0;
        }

        if (_module != uint.MaxValue)
        {
            Unload(_module);
            ServiceLookup.Get<IAudioTrace>().Note($"unloaded speech sink {Sink} (module {_module})");
            _module = uint.MaxValue;
        }

        _connection.Dispose();
        _connection = null;
    }

    private void RemoveStaleSinks()
    {
        nint operation = 0;
        Connection.Locked(() => operation = ServiceLookup.Get<IPulseAudio>().ContextListModules(Connection.Context, Connection.Mainloop, module =>
        {
            if (string.Equals(module.Name, "module-null-sink", StringComparison.Ordinal) && module.Argument is { } argument && argument.Contains("sink_name=" + SinkPrefix, StringComparison.Ordinal))
            {
                _modules.Add(module.Index);
            }
        }));
        Await(operation, "list modules");
        foreach (uint stale in _modules)
        {
            Unload(stale);
            ServiceLookup.Get<IAudioTrace>().Note($"unloaded stale speech sink module {stale}");
        }
    }

    private void LoadSink()
    {
        nint operation = 0;
        string argument = $"sink_name={Sink} sink_properties=device.description={Sink} rate={MixerCore.SampleRate} channels=1";
        Connection.Locked(() => operation = ServiceLookup.Get<IPulseAudio>().ContextLoadModule(Connection.Context, "module-null-sink", argument, Connection.Mainloop, index => _module = index));
        Await(operation, "load the speech sink");
        if (_module == uint.MaxValue)
        {
            throw new InvalidOperationException("The speech sink did not load.");
        }

        ServiceLookup.Get<IAudioTrace>().Note($"loaded speech sink {Sink} (module {_module})");
    }

    private void Unload(uint module)
    {
        nint operation = 0;
        Connection.Locked(() => operation = ServiceLookup.Get<IPulseAudio>().ContextUnloadModule(Connection.Context, module, Connection.Mainloop));
        Await(operation, "unload a speech sink");
    }

    // Waits for an operation to finish, then releases it.
    private void Await(nint operation, string what)
    {
        if (operation == 0)
        {
            throw new InvalidOperationException($"PulseAudio refused to {what}.");
        }

        Connection.WaitUntil(() => ServiceLookup.Get<IPulseAudio>().OperationGetState(operation) != OperationRunning, ServiceLookup.Get<TimeProvider>(), what);
        Connection.Locked(() => ServiceLookup.Get<IPulseAudio>().OperationUnref(operation));
    }

    private void StartMonitor()
    {
        Connection.Locked(() =>
        {
            _stream = Connection.NewStream("DENICE speech capture", 1);
            ServiceLookup.Get<IPulseAudio>().StreamSetReader(_stream, this);
            var attributes = new PulseBufferAttributes { MaximumLength = uint.MaxValue, TargetLength = uint.MaxValue, Prebuffer = uint.MaxValue, MinimumRequest = uint.MaxValue, FragmentSize = 480 * 4 };
            if (ServiceLookup.Get<IPulseAudio>().StreamConnectRecord(_stream, Sink + ".monitor", in attributes, PulseNative.AdjustLatency) < 0)
            {
                throw new InvalidOperationException("The speech sink's monitor could not be recorded.");
            }
        });
        Connection.WaitUntil(() => ServiceLookup.Get<IPulseAudio>().StreamGetState(_stream) == PulseNative.StreamReady, ServiceLookup.Get<TimeProvider>(), "the speech monitor stream");
        ServiceLookup.Get<IAudioTrace>().Note($"recording {Sink}.monitor into the mixer");
    }

    private void Queue(ReadOnlySpan<float> samples)
    {
        int sounding = 0;
        foreach (float sample in samples)
        {
            sounding += Math.Abs(sample) > 1e-4f ? 1 : 0;
        }

        // The monitor's clock can run faster than the mixer's output clock (measured on PipeWire: the queue grew to
        // 0.82-0.94 s by the first utterance). A fully silent block is dropped while more than twice the prebuffer is
        // queued, so the queue returns to its target during silence; sounding samples are never dropped.
        if (_armed && sounding == 0 && _ring.Pending > 2L * _ring.PrebufferFrames)
        {
            Interlocked.Add(ref _trimmedFrames, samples.Length);
        }
        else if (_armed)
        {
            long queuedFrom = _ring.Written;
            long pending = _ring.Pending;
            _ = _ring.Write(samples, samples);
            TimeProvider clock = ServiceLookup.Get<TimeProvider>();
            long host = FrameClock.Nanoseconds(clock.GetTimestamp(), clock.TimestampFrequency);
            ServiceLookup.Get<ISpeechCaptureObserver>().OnCaptured(samples, queuedFrom, pending, _ring.Overflows, host);
        }

        Interlocked.Add(ref _framesCaptured, samples.Length);
        Interlocked.Add(ref _soundingFrames, sounding);
    }
}
