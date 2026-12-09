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
    private const int AudioWarmupRunSeconds = 50;

    // Keep the same AudioProofPage ramp as the other browser-audio proofs. All offsets and durations are Web Audio seconds.
    private const string AudioWarmupScript = """
        <button style="background:red;width:150px;height:80px">Recording fixture</button>
        <script>
        (() => {
          let c, id = 0, last;
          const ended = [];
          window.audioWarmup = {
            async schedule(open, phases) {
              if (open) { c = context(); id++; await c.resume(); }
              if (!c || c.state !== 'running') throw new Error('AudioContext did not start');
              const pcm = ramp(c, 0), at = c.currentTime, pageMs = performance.now();
              const output = c.getOutputTimestamp();
              const planned = phases.map(([name, delay, duration]) => {
                const s = c.createBufferSource(), start = at + delay, end = start + duration;
                s.buffer = pcm; s.loop = duration > pcm.duration; s.connect(c.destination);
                const contextId = id;
                last = new Promise(resolve => {
                  s.onended = () => {
                    ended.push({ name, contextId, pageMs: performance.now() });
                    resolve();
                  };
                });
                s.start(start); s.stop(end);
                return { name, start, end };
              });
              return { contextId: id, state: c.state, contextSeconds: at, pageMs, output, planned };
            },
            async close() {
              await c.close();
              return { contextId: id, state: c.state, pageMs: performance.now() };
            },
            async finish() {
              await last;
              return { ended, pageMs: performance.now(), output: c.getOutputTimestamp() };
            }
          };
        })();
        </script>
        """;

    private static readonly TimeSpan WarmupDevToolsTimeout = TimeSpan.FromSeconds(6);

    private static bool AudioDiagnosticSelected(string trait, string value)
    {
        string? filter = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_GPU_TEST_FILTER");
        string requested = AudioDiagnosticFilterPrefix + trait + "=" + value;
        return string.Equals(filter, requested, StringComparison.Ordinal)
            || string.Equals(filter, "(Category=GpuHardware)&((" + requested + "))", StringComparison.Ordinal);
    }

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
        IStartupTimeline startup = new StartupTimeline(clock.GetTimestamp(), line => trace.Event(line), () => showFinished.TrySetResult());
        using var stop = new CancellationTokenSource();
        IRunControl control = ServiceLookup.Get<IRunControl>();
        Task drive = Task.Run(async () =>
        {
            try
            {
                await DriveAudioWarmupAsync(trace, showFinished.Task, warm, stop.Token).ConfigureAwait(false);
            }
            finally
            {
                control.RequestEnd();
            }
        });

        string recording = Path.Combine(output, "browser-audio.mp4");
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        string page = AudioProofPage.Html.Replace("</body>", AudioWarmupScript + "</body>", StringComparison.Ordinal);
        try
        {
            IApplicationSession session = FixedApplicationSession.Create(new Uri("data:text/html," + Uri.EscapeDataString(page)));
            int exit = desktop.RunAndShutDown(run => run.Run(session, startup, recording, AudioWarmupRunSeconds, control, clock, Path.Combine(output, "browser-cache"), RecordingDebugPort, TimeSpan.FromSeconds(10), webEngineGpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess, recordingSize: null));
            Assert.Equal(0, exit);
            Assert.True(drive.IsCompleted, "The diagnostic driver did not finish before the recording stopped.");
            drive.GetAwaiter().GetResult();
        }
        finally
        {
            stop.Cancel();
            trace.Save(output, speakers);
            ServiceLookup.Get<IConsole>().WriteLine(desktop.LastFrameStatistics);
        }

        RecordingAssert.NoError(desktop.LastRecordingError);
        Assert.Null(desktop.LastAudioError);
        Assert.True(trace.Complete, "The bounded diagnostic trace overflowed or did not receive mixer and recorder samples.");
        Assert.True(!productionOutput || trace.PulseOutput, "The production arm did not use PulseAudio.");
        float[] left = new LinuxRecordingDecoder(ServiceLookup.Get<IFileReader>(), clock).DecodeLeftChannel(recording);
        List<LossyRampAnalysis.Segment> segments = LossyRampAnalysis.Find(left);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(output, "decoded-segments.txt"), string.Join("\n", segments));
    }

    private static async Task DriveAudioWarmupAsync(AudioWarmupTrace trace, Task showFinished, bool warm, CancellationToken stop)
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        Task bootOver = ObserveBootAsync();
        using DevToolsSession page = await DevToolsSession.AttachAsync(RecordingDebugPort, clock).ConfigureAwait(false);
        long attached = clock.GetTimestamp();
        while (!string.Equals(await page.EvaluateAsync("typeof window.audioWarmup", WarmupDevToolsTimeout).ConfigureAwait(false), "\"object\"", StringComparison.Ordinal))
        {
            if (clock.GetElapsedTime(attached) > TimeSpan.FromSeconds(12))
            {
                throw new TimeoutException("The browser audio fixture page did not load.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), clock, stop).ConfigureAwait(false);
        }

        if (warm)
        {
            await Evaluate("warm-up ramps", """window.audioWarmup.schedule(true, [["warm-one",0.1,0.4],["warm-two",0.6,0.4]])""").ConfigureAwait(false);
            await Evaluate("warm-up ended", "window.audioWarmup.finish()").ConfigureAwait(false);
        }

        await bootOver.ConfigureAwait(false);
        await Evaluate("first measured sequence", $$"""window.audioWarmup.schedule({{(warm ? "false" : "true")}}, [["first",0.1,0.4],["after-silence",2.5,0.4],["tail",3.2,0.4]])""").ConfigureAwait(false);
        long first = clock.GetTimestamp();
        await Task.Delay(TimeSpan.FromSeconds(4), clock, stop).ConfigureAwait(false);
        await Evaluate("close first context", "window.audioWarmup.close()").ConfigureAwait(false);
        TimeSpan untilFresh = TimeSpan.FromSeconds(20) - clock.GetElapsedTime(first);
        if (untilFresh > TimeSpan.Zero)
        {
            await Task.Delay(untilFresh, clock, stop).ConfigureAwait(false);
        }

        await Evaluate("new context sequence", """window.audioWarmup.schedule(true, [["fresh",0.1,0.4],["sustained",1,10],["after-idle",17,0.4]])""").ConfigureAwait(false);

        // The next call waits for the post-idle ramp's actual end. Leave 200 ms for native delivery.
        await Task.Delay(TimeSpan.FromSeconds(16), clock, stop).ConfigureAwait(false);
        await Evaluate("source end events", "window.audioWarmup.finish()").ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(200), clock, stop).ConfigureAwait(false);
        await Evaluate("close second context", "window.audioWarmup.close()").ConfigureAwait(false);

        async Task ObserveBootAsync()
        {
            await WaitForBootShowAsync(() => stop.IsCancellationRequested || BootShowOver(showFinished)).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            trace.Event("show finished and all host sound mixed");
        }

        async Task Evaluate(string phase, string expression)
        {
            stop.ThrowIfCancellationRequested();
            long before = trace.Now;
            string result = await page.EvaluateAsync(expression, WarmupDevToolsTimeout).ConfigureAwait(false);
            JsonNode? reply = JsonNode.Parse(result);
            trace.Browser(phase, before, reply);
            Assert.True(reply is JsonObject obj && !obj.ContainsKey("exception"), $"The browser did not complete {phase}: {result}");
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
    /// Bounded test taps. The mixer and recorder each have one writer. They copy into allocated arrays and do not log,
    /// lock, allocate, or perform I/O while the run is active. Startup and DevTools metadata use a separate concurrent queue.
    /// </summary>
    private sealed class AudioWarmupTrace(TimeProvider clock) : IRedirectionProbe
    {
        private const int SampleRate = RecordingAudioTimeline.SampleRate;

        // The design source for the baked Inviting asset stops its Thump oscillator 450 ms after the WAV cue.
        private const int ThumpFrames = SampleRate * 450 / 1000;
        private const int CaptureSeconds = AudioWarmupRunSeconds + 15;
        private const int MaximumBlocks = CaptureSeconds * 400;
        private readonly float[] _left = new float[CaptureSeconds * SampleRate];
        private readonly float[] _right = new float[CaptureSeconds * SampleRate];
        private readonly float[] _recorded = new float[CaptureSeconds * SampleRate * AudioTrack.Channels];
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

        // AudioTrace emits lifecycle notes away from the mixer callback. Ignore its high-volume counters and calls.
        void IRedirectionProbe.Note(string text)
        {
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

        void IRedirectionProbe.Call(nint handle, string call, string? detail)
        {
        }

        void IRedirectionProbe.OwnHandle(nint handle)
        {
        }

        internal void Event(string label, long? nanoseconds = null)
        {
            var row = new JsonObject { ["hostNanoseconds"] = nanoseconds ?? Now, ["event"] = label };
            _events.Enqueue(row.ToJsonString());
        }

        internal void Browser(string label, long before, JsonNode? result)
        {
            var row = new JsonObject { ["hostNanoseconds"] = Now, ["requestNanoseconds"] = before, ["event"] = label, ["browser"] = result };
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
            SaveSamples("recorder-stereo.f32le", _recorded.AsSpan(0, _recordedFrames * AudioTrack.Channels));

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
                    interleaved.AsSpan(0, frames * AudioTrack.Channels).CopyTo(trace._recorded.AsSpan(trace._recordedFrames * AudioTrack.Channels));
                    trace._recordedFrames += frames;
                }

                input.Write(interleaved, frames, samplePosition);
                _completedWrites++;
            }

            public void End() => input.End();
        }
    }
}
