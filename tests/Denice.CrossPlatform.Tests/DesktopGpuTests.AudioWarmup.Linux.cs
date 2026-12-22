// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

public sealed partial class DesktopGpuTests
{
    private const string AudioWarmupDiagnostic = "AudioWarmup";
    private const string AudioOutputTrait = "AudioOutput";
    private const string AudioOutputDiagnostic = "Comparison";
    private const string AudioDiagnosticFilterPrefix = "FullyQualifiedName=Denice.CrossPlatform.Tests.DesktopGpuTests."
        + nameof(DesktopRecordingCarriesVideoAndBrowserAudioFromTheFirstSample) + "&";

    private const string AudioWarmupColdScenario = "audio-warmup-cold";
    private const string AudioWarmupPreparedScenario = "audio-warmup-prepared";
    private const string AudioOutputProductionScenario = "audio-output-production";

    /// <summary>
    /// The warm-up scenarios' Diagnostics script (the specification's Linux prepared and cold AudioContext documents, which
    /// differ only in whether the first measured sequence reuses the prepared context, <c>OPEN</c>): once the boot show and
    /// its sound are over, the first measured ramps on context first, its close 4 s after they were sent, a fresh context
    /// 20 s after them with the fresh, ten-second sustained and after-idle ramps, 200 ms for their delivery, its close,
    /// then the application's stop. All offsets and durations are Web Audio seconds; the ramps are the Diagnostics module's,
    /// the AudioProofPage ramp of 19200 samples.
    /// </summary>
    private const string AudioWarmupScript = """
        language: denice-script/1
        run:
        - call:
            action: fixture.wait
            with:
              name: boot-audio-ended
              timeout: 45
        - call:
            action: diagnostics.audio.sequence
            with:
              name: first-measured
              context: first
              open: OPEN
              keepOpen: true
              segments:
              - name: first
                waveform: ramp
                offset: 0.1
                seconds: 0.4
                level: 0.5
                channel: left
              - name: after-silence
                waveform: ramp
                offset: 2.5
                seconds: 0.4
                level: 0.5
                channel: left
              - name: tail
                waveform: ramp
                offset: 3.2
                seconds: 0.4
                level: 0.5
                channel: left
              timeout: 6
        - call:
            action: diagnostics.wait
            with:
              since: first-measured.started
              seconds: 4
        - call:
            action: diagnostics.audio.close
            with:
              context: first
              timeout: 6
        - call:
            action: diagnostics.wait
            with:
              since: first-measured.started
              seconds: 20
        - call:
            action: diagnostics.audio.sequence
            with:
              name: fresh-measured
              context: fresh
              open: true
              keepOpen: true
              segments:
              - name: fresh
                waveform: ramp
                offset: 0.1
                seconds: 0.4
                level: 0.5
                channel: left
              - name: sustained
                waveform: ramp
                offset: 1
                seconds: 10
                level: 0.5
                channel: left
              - name: after-idle
                waveform: ramp
                offset: 17
                seconds: 0.4
                level: 0.5
                channel: left
              timeout: 24
        - call:
            action: pause
            with:
              seconds: 0.2
        - call:
            action: diagnostics.audio.close
            with:
              context: fresh
              timeout: 6
        - call:
            action: application.stop
        - end:
        """;

    /// <summary>
    /// The prepared scenario's preparation, during boot as the page loads, before the script starts: the original warm-one
    /// and warm-two ramps at 0.1 and 0.6 s on context first, opened and kept open for the script's first measured ramps,
    /// bounded at six seconds.
    /// </summary>
    private static readonly AudioSequence WarmupPreparation = new(
        "warm-up",
        "first",
        Open: true,
        KeepOpen: true,
        [
            new AudioSegment("warm-one", AudioWaveform.Ramp, TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.4), 0.5, AudioChannel.Left, null),
            new AudioSegment("warm-two", AudioWaveform.Ramp, TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(0.4), 0.5, AudioChannel.Left, null),
        ],
        TimeSpan.FromSeconds(6));

    private static bool AudioDiagnosticSelected(string trait, string value)
    {
        string? filter = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_GPU_TEST_FILTER");
        string requested = AudioDiagnosticFilterPrefix + trait + "=" + value;
        return string.Equals(filter, requested, StringComparison.Ordinal)
            || string.Equals(filter, "(Category=GpuHardware)&((" + requested + "))", StringComparison.Ordinal);
    }

    /// <summary>
    /// Records one warm-up scenario on Denice's normal UI, through its Diagnostics script (<see cref="AudioWarmupScript"/>):
    /// cold opens a fresh context for the first measured ramps; prepared reuses the context its preparation opened during
    /// boot (<see cref="WarmupPreparation"/>), made for the script's own execution and run through the same browser
    /// operation the script's sequences use; production-output is cold over the production Linux output. The script ends
    /// the run once its sequences complete; the fixture child's own bound remains the failure bound.
    /// </summary>
    private static void RecordAudioWarmup(TestLayer layer, string output, bool warm, bool productionOutput = false)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        var trace = new AudioWarmupTrace(clock);
        using FakeMixerOutput? speakers = productionOutput ? null : new FakeMixerOutput(renderCycle: trace.Render, observeWake: trace.Wake, missedSlots: LinuxMissedSlots);
        if (speakers is not null)
        {
            layer.Use<IMixerOutput>(speakers);
        }
        else
        {
            var outputDevice = (LinuxMixerOutput)ServiceLookup.Get<IMixerOutput>();
            outputDevice.ObservePulseRender = trace.PulseRender;
        }

        trace.Event(productionOutput ? "production Linux audio output; headless PulseAudio null sink" : "simulated output; fixed 240-frame slots, missed slots rendered as PulseAudio requests them");
        layer.Use<IRedirectionProbe>(trace).Wrap<IVideoEncoder>(encoder => new WindowSizeHost(encoder, trace.Observe, trace.Video));
        var showFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid? execution = warm ? ServiceLookup.Get<IRandomGenerator>().NewGuid() : null;
        using var stop = new CancellationTokenSource();

        // The script's measurement waits for the boot show and its sound, and, prepared, for its preparation.
        Task bootAudioEnded = Task.WhenAll(WarmupBootOverAsync(trace, showFinished.Task, clock), warm ? prepared.Task : Task.CompletedTask);
        using FixtureScript script = FixtureScript.Load(AudioWarmupScript.Replace("OPEN", warm ? "false" : "true", StringComparison.Ordinal), new Dictionary<string, Task>(StringComparer.Ordinal) { ["boot-audio-ended"] = bootAudioEnded }, clock, execution);
        IApplicationSession application = ServiceLookup.Get<ApplicationSessionMaker>()(address => trace.Event("application page ready at " + address), null);
        using var release = application as IDisposable;
        script.Show(application, FixtureChildProcess.Stage);
        IStartupTimeline startup = script.Timeline(clock.GetTimestamp(), line => trace.Event(line), () => showFinished.TrySetResult());
        if (execution is { } preparing)
        {
            startup = new PreparedAtReady(startup, () => _ = PrepareWarmupAsync(preparing, trace, prepared, stop.Token));
        }

        string recording = Path.Combine(output, "browser-audio.mp4");
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        try
        {
            _ = layer.Settings(s => s.Run(recording));
            int exit = desktop.RunAndShutDown(run => run.Run(application, startup));
            Assert.Equal(0, exit);
            _ = script.Passed();
        }
        finally
        {
            stop.Cancel();
            if (execution is { } unused && !script.Started)
            {
                ServiceLookup.Get<IBrowserDiagnostics>().ReleaseAsync(unused).GetAwaiter().GetResult();
            }

            trace.Save(output, speakers);
            ServiceLookup.Get<IConsole>().WriteLine(desktop.LastFrameStatistics);
        }

        AssertWarmupRecorded(desktop, trace, productionOutput, recording, output, clock);
    }

    /// <summary>
    /// Checks a warm-up run's recording and trace, and keeps the decoded segments beside them: no recording or audio error, a
    /// complete trace, the production arm on PulseAudio.
    /// </summary>
    private static void AssertWarmupRecorded(IPlatformDesktop desktop, AudioWarmupTrace trace, bool productionOutput, string recording, string output, TimeProvider clock)
    {
        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(trace.Complete, "The bounded diagnostic trace overflowed or did not receive mixer and recorder samples.");
        Assert.True(!productionOutput || trace.PulseOutput, "The production arm did not use PulseAudio.");
        float[] left = new LinuxRecordingDecoder(ServiceLookup.Get<IFileReader>(), clock).DecodeLeftChannel(recording);
        List<LossyRampAnalysis.Segment> segments = LossyRampAnalysis.Find(left);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(output, "decoded-segments.txt"), string.Join("\n", segments));
    }

    /// <summary>Waits until the boot show is over and its sound has played out, and records it in the trace.</summary>
    private static async Task WarmupBootOverAsync(AudioWarmupTrace trace, Task showFinished, TimeProvider clock)
    {
        await BootAudio.WhenOverAsync(() => BootAudio.Over(showFinished), clock).ConfigureAwait(false);
        trace.Event("show finished and all host sound mixed");
    }

    /// <summary>
    /// The prepared scenario's preparation, through the browser operation the script's sequences use, for the script's own
    /// execution; its end or failure completes <paramref name="prepared"/>.
    /// </summary>
    private static async Task PrepareWarmupAsync(Guid execution, AudioWarmupTrace trace, TaskCompletionSource prepared, CancellationToken stop)
    {
        try
        {
            await ServiceLookup.Get<IBrowserDiagnostics>().SequenceAsync(execution, WarmupPreparation, stop).ConfigureAwait(false);
            trace.Event("warm-up ended");
            prepared.TrySetResult();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            trace.Event("warm-up failed: " + error.Message);
            prepared.TrySetException(error);
        }
    }

    // The fixture results validator expects the original test name. This explicit selection runs both diagnostic arms
    // through the existing child harness while ordinary discovery and the original assertion keep their existing paths.
    private async Task RunAudioDiagnosticAsync(string secondScenario)
    {
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "hardware-fixture-output");
        int? cold = await Run(AudioWarmupColdScenario).ConfigureAwait(false);
        int? comparison = await Run(secondScenario).ConfigureAwait(false);
        Assert.True(cold == 0 && comparison == 0, $"Browser audio diagnostic: {AudioWarmupColdScenario} {Describe(cold)}, {secondScenario} {Describe(comparison)}.");

        static string Describe(int? exit) => exit is int code ? string.Create(CultureInfo.InvariantCulture, $"exit {code}") : "timed out";

        async Task<int?> Run(string scenario)
        {
            try
            {
                return await FixtureChildProcess.RunAsync(_output, scenario, Path.Combine(directory, scenario), [], CaptureThreadStatesAsync).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The harness captured and stopped this child. Preserve the comparison by collecting the other arm.
                return null;
            }
        }
    }

    /// <summary>
    /// The start's timeline with the prepared scenario's preparation started once, as the screen's page is ready: the
    /// original point during boot, on the page the script then runs on, before the boot show's thump starts the script.
    /// </summary>
    private sealed class PreparedAtReady(IStartupTimeline timeline, Action prepare) : IStartupTimeline
    {
        private int _prepared;

        public void FirstFrame() => timeline.FirstFrame();

        public void Ready()
        {
            timeline.Ready();
            if (Interlocked.Exchange(ref _prepared, 1) == 0)
            {
                prepare();
            }
        }

        public void FellBack() => timeline.FellBack();

        public void Failed() => timeline.Failed();

        public void Thump() => timeline.Thump();

        public void ShowFinished() => timeline.ShowFinished();
    }

    /// <summary>
    /// Bounded test taps. The mixer and recorder each have one writer. They copy into allocated arrays and do not log,
    /// lock, allocate, or perform I/O while the run is active. Startup metadata and the browser's published evidence use a separate concurrent queue.
    /// </summary>
    private sealed class AudioWarmupTrace(TimeProvider clock) : IRedirectionProbe
    {
        private const int SampleRate = IAudioTrackInput.SampleRate;

        // The design source for the baked Inviting asset stops its Thump oscillator 450 ms after the WAV cue.
        private const int ThumpFrames = SampleRate * 450 / 1000;

        // The script ends the run once its sequences complete, about 45 s after the start; the taps hold 65 s.
        private const int CaptureSeconds = 65;
        private const int MaximumBlocks = CaptureSeconds * 400;
        private readonly float[] _left = new float[CaptureSeconds * SampleRate];
        private readonly float[] _right = new float[CaptureSeconds * SampleRate];
        private readonly float[] _recorded = new float[CaptureSeconds * SampleRate * IAudioTrackInput.Channels];
        private readonly AudioBlock[] _cycles = new AudioBlock[MaximumBlocks];
        private readonly AudioBlock[] _writes = new AudioBlock[MaximumBlocks];
        private readonly NativeEvent[] _native = new NativeEvent[512];
        private readonly WakeSample[] _wakes = new WakeSample[MaximumBlocks];
        private readonly QueueSample[] _audioDepth = new QueueSample[MaximumBlocks * 4];
        private readonly VideoSample[] _video = new VideoSample[MaximumBlocks];
        private readonly ConcurrentQueue<string> _events = new();
        private int _wakeCount;
        private int _audioDepthCount;
        private int _videoCount;
        private int _cycleCount;
        private int _mixedFrames;
        private int _writeCount;
        private int _recordedFrames;
        private int _nativeCount;
        private bool _mixOverflow;
        private bool _writeOverflow;
        private bool _timelineOverflow;
        private bool _pulseOutput;

        internal long Now => FrameClock.Nanoseconds(clock.GetTimestamp(), clock.TimestampFrequency);

        internal bool Complete => !_mixOverflow && !_writeOverflow && !_timelineOverflow && _nativeCount <= _native.Length && _cycleCount > 0 && _writeCount > 0;

        internal bool PulseOutput => _pulseOutput;

        // AudioTrace emits lifecycle notes away from the mixer callback. Ignore its high-volume counters and calls. The
        // browser's Diagnostics operations publish each stage's evidence here (context time, sample rate, planned intervals,
        // output timestamp and source ends), kept as browser events.
        void IRedirectionProbe.Note(string text)
        {
            if (text.StartsWith("browser audio ", StringComparison.Ordinal))
            {
                Event(text);
                return;
            }

            bool outputStarted = text.StartsWith("DENICE mixer output: libpulse playback stream", StringComparison.Ordinal);
            if (outputStarted)
            {
                _pulseOutput = true;
            }

            if (!outputStarted && !text.StartsWith("redirected pa_stream_connect_playback ", StringComparison.Ordinal)
                && !text.StartsWith("pa_stream_disconnect ", StringComparison.Ordinal)
                && !text.StartsWith("pa_stream_cork ", StringComparison.Ordinal)
                && !text.StartsWith("pa_stream_flush ", StringComparison.Ordinal))
            {
                return;
            }

            int index = Interlocked.Increment(ref _nativeCount) - 1;
            if ((uint)index < _native.Length)
            {
                _native[index] = new NativeEvent(Now, text);
            }
        }

        void IRedirectionProbe.Count(string name, long amount)
        {
        }

        void IRedirectionProbe.RecordCall(Handle stream, string name, string? detail)
        {
        }

        void IRedirectionProbe.OwnHandle(Handle stream)
        {
        }

        internal void Event(string label, long? nanoseconds = null)
        {
            var row = new JsonObject { ["hostNanoseconds"] = nanoseconds ?? Now, ["event"] = label };
            _events.Enqueue(row.ToJsonString());
        }

        internal void Wake(long beforeWait, long woke, long requested, long selected)
        {
            if (_wakeCount >= _wakes.Length)
            {
                _timelineOverflow = true;
                return;
            }

            long started = FrameClock.Nanoseconds(beforeWait, clock.TimestampFrequency);
            long ended = FrameClock.Nanoseconds(woke, clock.TimestampFrequency);
            _wakes[_wakeCount++] = new WakeSample(started, ended, requested, selected);
        }

        internal void Video(IVideoEncoder encoder, string operation, long frame)
        {
            if (_videoCount >= _video.Length)
            {
                _timelineOverflow = true;
                return;
            }

            var linux = (LinuxVideoEncoder)encoder;
            _video[_videoCount++] = new VideoSample(Now, operation, frame, linux.QueuedVideoBuffers, linux.HeldVideoFrames);
        }

        internal void Render(IMixerRender render, float[] left, float[] right, long slotNanoseconds, long cycleSample)
        {
            long started = Now;
            render.RenderCycle(left, right, slotNanoseconds);
            CaptureRender(left, right, started, slotNanoseconds, cycleSample);
        }

        internal void PulseRender(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long hostNanoseconds) =>
            CaptureRender(left, right, hostNanoseconds, hostNanoseconds, _mixedFrames);

        internal IAudioTrackInput Observe(IAudioTrackInput input) => new AudioTap(input, this);

        internal void Save(string output, FakeMixerOutput? speakers)
        {
            IFileWriter files = ServiceLookup.Get<IFileWriter>();
            ObserveMixedBrowserSignals();

            foreach (NativeEvent entry in _native.AsSpan(0, Math.Min(_nativeCount, _native.Length)))
            {
                Event(entry.Text, entry.HostNanoseconds);
            }

            if (speakers is not null)
            {
                Event($"mixer cycles skipped={speakers.SkippedCycles}; late wakes={speakers.LateWakes}; longest late ticks={speakers.LongestLate.Ticks}");
            }

            Event($"mix overflow={_mixOverflow}; write overflow={_writeOverflow}; timeline overflow={_timelineOverflow}; native events={_nativeCount}");
            SaveProgress(files, output);

            files.WriteAllText(Path.Combine(output, "events.jsonl"), string.Join("\n", _events));
            SaveBlocks("mixer-cycles.csv", _cycles, _cycleCount);
            SaveBlocks("recorder-writes.csv", _writes, _writeCount);
            SaveSamples("mixer-left.f32le", _left.AsSpan(0, _mixedFrames));
            SaveSamples("mixer-right.f32le", _right.AsSpan(0, _mixedFrames));
            SaveSamples("recorder-stereo.f32le", _recorded.AsSpan(0, _recordedFrames * IAudioTrackInput.Channels));

            void SaveBlocks(string file, AudioBlock[] blocks, int count)
            {
                var csv = new StringBuilder("host_nanoseconds,timeline_sample,slot_nanoseconds,pcm_frame,frames,render_started_nanoseconds\n");
                foreach (AudioBlock block in blocks.AsSpan(0, count))
                {
                    csv.Append(CultureInfo.InvariantCulture, $"{block.HostNanoseconds},{block.TimelineSample},{block.SlotNanoseconds},{block.PcmFrame},{block.Frames},{block.StartedNanoseconds}\n");
                }

                files.WriteAllText(Path.Combine(output, file), csv.ToString());
            }

            void SaveSamples(string file, ReadOnlySpan<float> samples) => files.WriteAllBytesAsync(
                Path.Combine(output, file), MemoryMarshal.AsBytes(samples).ToArray(), CancellationToken.None).GetAwaiter().GetResult();
        }

        private void CaptureRender(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long started, long slotNanoseconds, long cycleSample)
        {
            long rendered = Now;
            if (_cycleCount == _cycles.Length || left.Length > _left.Length - _mixedFrames)
            {
                _mixOverflow = true;
                return;
            }

            _cycles[_cycleCount++] = new AudioBlock(rendered, cycleSample, slotNanoseconds, _mixedFrames, left.Length, started);
            left.CopyTo(_left.AsSpan(_mixedFrames));
            right.CopyTo(_right.AsSpan(_mixedFrames));
            _mixedFrames += left.Length;
        }

        private void SaveProgress(IFileWriter files, string output)
        {
            var wakes = new StringBuilder("wait_started_nanoseconds,woke_nanoseconds,requested_slot,selected_slot\n");
            foreach (WakeSample item in _wakes.AsSpan(0, _wakeCount))
            {
                wakes.Append(CultureInfo.InvariantCulture, $"{item.WaitStarted},{item.Woke},{item.Requested},{item.Selected}\n");
            }

            var audio = new StringBuilder("host_nanoseconds,appsrc_buffers,completed_writes\n");
            foreach (QueueSample item in _audioDepth.AsSpan(0, _audioDepthCount))
            {
                audio.Append(CultureInfo.InvariantCulture, $"{item.HostNanoseconds},{item.AppSrcBuffers},{item.CompletedWrites}\n");
            }

            var video = new StringBuilder("host_nanoseconds,operation,frame,appsrc_buffers,cuda_frames\n");
            foreach (VideoSample item in _video.AsSpan(0, _videoCount))
            {
                video.Append(CultureInfo.InvariantCulture, $"{item.HostNanoseconds},{item.Operation},{item.Frame},{item.AppSrcBuffers},{item.CudaFrames}\n");
            }

            files.WriteAllText(Path.Combine(output, "mixer-wakes.csv"), wakes.ToString());
            files.WriteAllText(Path.Combine(output, "recorder-audio-queue.csv"), audio.ToString());
            files.WriteAllText(Path.Combine(output, "recorder-video-progress.csv"), video.ToString());
        }

        private bool AudioReady(GstAudioInput input, int completedWrites)
        {
            ulong level = input.QueuedBuffers;
            if (_audioDepthCount < _audioDepth.Length)
            {
                _audioDepth[_audioDepthCount++] = new QueueSample(Now, level, completedWrites);
            }
            else
            {
                _timelineOverflow = true;
            }

            return level < GstAudioInput.MaximumQueuedBuffers;
        }

        private void ObserveMixedBrowserSignals()
        {
            // Warm-up PCM is left-only. The unchanged right-channel host waveform anchors the actual mixed cue on the
            // mixer clock without reading private desktop state or mistaking the planned frame-clock cue for audio output.
            HostSound host = HostSound.Inviting;
            ReadOnlySpan<float> played = _right.AsSpan(0, _mixedFrames);
            ReadOnlySpan<float> signature = host.Right.Slice(host.CueFrame, 32);
            int cue = played.IndexOf(signature);
            int hostStart = cue - host.CueFrame;
            if (hostStart >= 0 && host.Frames <= played.Length - hostStart && played.Slice(hostStart, host.Frames).SequenceEqual(host.Right))
            {
                Event("Inviting cue in mixer PCM", MixedTime(cue));
                if (cue + ThumpFrames < hostStart + host.Frames)
                {
                    Event("Inviting Thump end in mixer PCM (design sample)", MixedTime(cue + ThumpFrames));
                }

                Event("last Inviting sample in mixer PCM", MixedTime(hostStart + host.Frames - 1));
                float[] browser = _left.AsSpan(0, _mixedFrames).ToArray();
                ReadOnlySpan<float> hostLeft = host.Left;
                for (int frame = 0; frame < hostLeft.Length; frame++)
                {
                    browser[hostStart + frame] -= hostLeft[frame];
                }

                foreach (LossyRampAnalysis.Segment segment in LossyRampAnalysis.Find(browser))
                {
                    var row = new JsonObject
                    {
                        ["event"] = "browser signal in mixer after subtracting the Inviting asset",
                        ["hostNanoseconds"] = MixedTime(segment.Onset),
                        ["lastHostNanoseconds"] = MixedTime(segment.End),
                        ["pcmFrame"] = segment.Onset,
                        ["frames"] = segment.Length,
                        ["shape"] = segment.ToString(),
                    };
                    _events.Enqueue(row.ToJsonString());
                }
            }
            else
            {
                Event("no exact Inviting reference in mixer PCM; use the retained stereo samples to align the cue");
            }
        }

        private long MixedTime(int frame)
        {
            foreach (AudioBlock block in _cycles.AsSpan(0, _cycleCount))
            {
                if (frame < block.PcmFrame + block.Frames)
                {
                    return block.SlotNanoseconds + ((frame - block.PcmFrame) * 1_000_000_000L / SampleRate);
                }
            }

            throw new InvalidOperationException("The host sound sample did not have a mixer cycle.");
        }

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct AudioBlock(long HostNanoseconds, long TimelineSample, long SlotNanoseconds, int PcmFrame, int Frames, long StartedNanoseconds = 0);

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct WakeSample(long WaitStarted, long Woke, long Requested, long Selected);

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct QueueSample(long HostNanoseconds, ulong AppSrcBuffers, int CompletedWrites);

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct VideoSample(long HostNanoseconds, string Operation, long Frame, ulong AppSrcBuffers, int CudaFrames);

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct NativeEvent(long HostNanoseconds, string Text);

        private sealed class AudioTap(IAudioTrackInput input, AudioWarmupTrace trace) : IAudioTrackInput
        {
            private int _completedWrites;

            public bool IsReady => trace.AudioReady((GstAudioInput)input, _completedWrites);

            public void Write(float[] interleaved, int frames, long samplePosition)
            {
                long now = trace.Now;
                if (trace._writeCount == trace._writes.Length || frames > (CaptureSeconds * SampleRate) - trace._recordedFrames)
                {
                    trace._writeOverflow = true;
                }
                else
                {
                    trace._writes[trace._writeCount++] = new AudioBlock(now, samplePosition, 0, trace._recordedFrames, frames);
                    interleaved.AsSpan(0, frames * IAudioTrackInput.Channels).CopyTo(trace._recorded.AsSpan(trace._recordedFrames * IAudioTrackInput.Channels));
                    trace._recordedFrames += frames;
                }

                input.Write(interleaved, frames, samplePosition);
                _completedWrites++;
            }

            public void Complete() => input.Complete();
        }
    }
}
