// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Validation cases 1 to 7 of the approved per-stream conversion amendment, against the real AudioConverter. The class runs
/// alone, after the parallel tests (<see cref="AllocationMeasurements"/>).
/// </summary>
[Collection(AllocationMeasurements.Name)]
public sealed class StreamRateConverterTests(ITestOutputHelper output)
{
    private const double SourceRate = 44100;
    private const int WarmUpWindows = 10;
    private const int MeasuredWindows = 2;

    [Fact]
    public void Converts44100To48000AtTheSamePitchAndLevel()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 1: a 1 kHz sine at amplitude 0.5.
        float[] converted = Convert(source, source.Sine, 2, [], 512, 96000);
        float[] settled = converted[4800..];
        int crossings = settled.Zip(settled.Skip(1)).Count(pair => (pair.First < 0) != (pair.Second < 0));
        double hertz = crossings / 2.0 * 48000 / settled.Length;
        double peak = Math.Sqrt(settled.Average(sample => (double)sample * sample)) * Math.Sqrt(2);
        output.WriteLine($"pitch {hertz:F2} Hz, peak {peak:F5}");
        Assert.InRange(hertz, 999, 1001);
        Assert.InRange(20 * Math.Log10(peak / 0.5), -0.1, 0.1);
    }

    [Fact]
    public void OutputIsTheSameWhateverTheCycleSize()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 2: phase stays continuous across pulls of any size.
        float[] reference = Convert(source, source.Sine, 2, [], 4096, 48000);
        foreach (int cycle in new[] { 256, 512, 1024, 937 })
        {
            float[] pulled = Convert(source, source.Sine, 2, [], cycle, 48000);
            double worst = reference.Zip(pulled).Max(pair => Math.Abs(pair.First - pair.Second));
            output.WriteLine($"cycle {cycle}: largest difference {worst:E2}");
            Assert.True(worst < 1e-5, $"Pulling {cycle} frames at a time changed the output by {worst}.");
        }
    }

    [Fact]
    public void FirstOutputSampleIsTheStreamsFirstSampleAndPrimingIsMeasured()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 3: a ramp 0.5 * (n + 1) / 44100; the output ramp's line, fitted after the filter settles, must pass through
        // input index 0 at output index 0 (zero latency), and the first output samples are reported as measured.
        float[] converted = Convert(source, source.Ramp, 2, [], 512, 9600, out Priming measured);
        double slope = 0.5 / SourceRate * SourceRate / 48000;
        double[] offsets = [.. Enumerable.Range(2000, 4000).Select(k => (converted[k] / slope) - 1 - (k * 1.0))];
        double delayOutputSamples = -offsets.Average();
        output.WriteLine($"prime leading/trailing frames {measured.Leading}/{measured.Trailing}; first output samples {string.Join(", ", converted[..6].Select(v => v.ToString("E3", System.Globalization.CultureInfo.InvariantCulture)))}; expected {string.Join(", ", Enumerable.Range(0, 6).Select(k => ((k + 1) * slope).ToString("E3", System.Globalization.CultureInfo.InvariantCulture)))}; fitted delay {delayOutputSamples:F3} output samples");
        Assert.InRange(delayOutputSamples, -1, 1);
        Assert.True(converted[0] > 0, "The first output sample must already carry the stream's first sample.");
    }

    [Fact]
    public void ChromiumSampleTimeAdvancesByExactlyThePreviousRequest()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 4: Chromium's glitch accounting needs mSampleTime to advance by the frames it last delivered.
        _ = Convert(source, source.Ramp, 2, [], 937, 48000);
        Assert.True(source.Requests.Count > 10);
        double expected = 0;
        foreach ((double sampleTime, uint frames, ulong host) in source.Requests.Select(request => (request.SampleTime, request.Frames, request.Host)))
        {
            Assert.Equal(expected, sampleTime);
            Assert.Equal(FakeSource.MixerHostTime, host);
            expected += frames;
        }
    }

    [Theory]
    [InlineData(1, new uint[] { }, new[] { 1f }, new[] { 1f })]
    [InlineData(6, new uint[] { 1, 2, 3, 4, 5, 6 }, new[] { 1f, 0f, 0.70710678f, 0f, 0.70710678f, 0f }, new[] { 0f, 1f, 0.70710678f, 0f, 0f, 0.70710678f })]
    [InlineData(4, new uint[] { 1, 2, 33, 34 }, new[] { 1f, 0f, 0.70710678f, 0f }, new[] { 0f, 1f, 0f, 0.70710678f })]
    public void FoldsTheLayoutToStereo(int channels, uint[] labels, float[] leftGains, float[] rightGains)
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 5: each channel carries 0.1 * (channel + 1); 48 kHz, so only the fold applies.
        float[] left = Convert(source, source.PerChannelConstant, channels, labels, 256, 256, out _, 48000, right: true, out float[] right);
        float expectedLeft = leftGains.Select((gain, channel) => gain * 0.1f * (channel + 1)).Sum();
        float expectedRight = rightGains.Select((gain, channel) => gain * 0.1f * (channel + 1)).Sum();
        Assert.Equal(expectedLeft, left[100], 5);
        Assert.Equal(expectedRight, right[100], 5);
    }

    [Fact]
    public void UnknownLayoutTakesTheFirstTwoChannelsAndSaysSo()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();
        using RedirectedStream stream = source.Stream(48000, 3, [1, 2, 999]);
        using StreamRateConverter converter = StreamRateConverter.Create(stream);
        Assert.Contains("999", converter.UnknownLayout, StringComparison.Ordinal);
        using RedirectedStream stereo = source.Stream(48000, 2, []);
        Assert.False(StreamRateConverter.IsNeeded(stereo));
        Assert.False(converter.Resamples);
    }

    [Fact]
    public void AFailedChromiumPullIsSilenceAndStillAdvancesTheSampleTime()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // A mono 48 kHz stream is only folded; when Chromium's callback fails, whatever it left in the buffers is not used.
        using RedirectedStream stream = source.Stream(48000, 1, []);
        using StreamRateConverter converter = StreamRateConverter.Create(stream);

        // The stream owns its converter as the redirection does, so the converter is disposed twice; both must be safe.
        stream.Converter = converter;
        source.Select(source.Failing);

        Assert.False(converter.Pull(FakeSource.MixerHostTime, 512));

        Assert.All(converter.Left[..512].ToArray(), sample => Assert.Equal(0f, sample));
        Assert.All(converter.Right[..512].ToArray(), sample => Assert.Equal(0f, sample));
        Assert.Equal(512, converter.SourceFrames);
        Assert.Equal(48000, converter.SourceRate);
        Assert.Equal(1u, converter.Channels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void RefusesAStreamWithNoChannelsOrMoreThanEight(int channels)
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();
        using RedirectedStream stream = source.Stream(48000, channels, []);
        RedirectionException refused = Assert.Throws<RedirectionException>(() => StreamRateConverter.Create(stream));
        Assert.Contains($"{channels} channels; 1 to 8 are supported", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResetDropsTheHistorySoOldSoundIsNotReplayed()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 6: loud sine, reset, then silence: nothing from before the reset may come out.
        using RedirectedStream stream = source.Stream(SourceRate, 2, []);
        using StreamRateConverter converter = StreamRateConverter.Create(stream);
        source.Select(source.Sine);
        for (int cycle = 0; cycle < 20; cycle++)
        {
            Assert.True(converter.Pull(FakeSource.MixerHostTime, 512));
        }

        converter.Reset();
        source.Select(source.Silence);
        Assert.True(converter.Pull(FakeSource.MixerHostTime, 512));
        float worst = converter.Left[..512].ToArray().Max(Math.Abs);

        Assert.True(worst < 1e-6, $"Sound from before the reset came out after it: {worst}.");
    }

    [Fact]
    public void TenThousandPullsAllocateNoManagedMemory()
    {
        var source = new FakeSource();
        using TestLayer layer = source.Begin();

        // Case 7 (managed half): the render-thread path must not allocate. Native allocation is measured separately.
        using RedirectedStream stream = source.Stream(SourceRate, 2, []);
        using StreamRateConverter converter = StreamRateConverter.Create(stream);
        source.Select(source.Sine);
        source.Recording = false;
        using var evidence = AllocationEvidence.Start();
        for (int cycle = 0; cycle < 100; cycle++)
        {
            _ = converter.Pull(FakeSource.MixerHostTime, 512);
        }

        // One-time runtime work (tiered recompilation, stub creation) can land in a window and allocate once (CI run
        // 46100513422 saw 2624 bytes; the Intel Mac in run 47467361927 saw 32664, then 0). So the path warms up until one
        // 10000-pull window allocates exactly zero, and every window measured after it must allocate exactly zero too: an
        // allocation per pull, or any allocation once warm, fails.
        // A window that allocated nothing can still be followed by one that allocates once: in run 47626081283 the pull
        // path's methods were still being promoted to their final tier (their last promotion, FakeSource.Fill, landed at
        // the start of measured window 2, where pull 97 allocated 7392 bytes), because the background compiler's queue
        // was full of the parallel tests' methods. So the warm-up also waits for a zero window in which none of the pull
        // path's methods was compiled again.
        var warmUp = new List<long>();
        while (warmUp.Count < WarmUpWindows && (warmUp.Count == 0 || warmUp[^1] != 0 || !evidence.Settled))
        {
            warmUp.Add(AllocatedOverPulls(converter, evidence));
        }

        long[] measured = [.. Enumerable.Range(0, MeasuredWindows).Select(_ => AllocatedOverPulls(converter, evidence))];
        source.Recording = true;
        output.WriteLine($"managed bytes allocated per 10000-pull window: warm-up {string.Join(", ", warmUp)}; measured {string.Join(", ", measured)}");
        if (warmUp[^1] != 0 || measured.Any(allocated => allocated != 0))
        {
            // Evidence for the cause, before any change to the warm-up (run 47570994146: warm-up 0, then 7952 once).
            output.WriteLine(evidence.Describe());
        }

        Assert.True(warmUp[^1] == 0 && evidence.Settled, $"No 10000-pull window allocated zero with the pull path's compilation settled within {WarmUpWindows} warm-up windows: {string.Join(", ", warmUp)}.");
        Assert.All(measured, allocated => Assert.True(allocated == 0, $"A 10000-pull window allocated {allocated} bytes after the warm-up."));
    }

    // Each pull's own allocation goes into the evidence's preallocated array, so measuring it allocates nothing; the
    // window's marks and its record are written outside the measured span.
    private static long AllocatedOverPulls(StreamRateConverter converter, AllocationEvidence evidence)
    {
        long[] pulls = evidence.BeginWindow();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long last = before;
        for (int cycle = 0; cycle < pulls.Length; cycle++)
        {
            _ = converter.Pull(FakeSource.MixerHostTime, 512);
            long now = GC.GetAllocatedBytesForCurrentThread();
            pulls[cycle] = now - last;
            last = now;
        }

        long allocated = last - before;
        evidence.EndWindow(allocated);
        return allocated;
    }

    private static float[] Convert(FakeSource source, RenderFunction signal, int channels, uint[] labels, int cycle, int total) => Convert(source, signal, channels, labels, cycle, total, out _);

    private static float[] Convert(FakeSource source, RenderFunction signal, int channels, uint[] labels, int cycle, int total, out Priming measured) =>
        Convert(source, signal, channels, labels, cycle, total, out measured, SourceRate, right: false, out _);

    private static float[] Convert(FakeSource source, RenderFunction signal, int channels, uint[] labels, int cycle, int total, out Priming measured, double rate, bool right, out float[] rightOutput)
    {
        using RedirectedStream stream = source.Stream(rate, channels, labels);
        using StreamRateConverter converter = StreamRateConverter.Create(stream);
        measured = new Priming(converter.PrimeLeadingFrames, converter.PrimeTrailingFrames);
        source.Select(signal);
        var left = new List<float>(total);
        var rightList = new List<float>(right ? total : 0);
        while (left.Count < total)
        {
            int frames = Math.Min(cycle, total - left.Count);
            Assert.True(converter.Pull(FakeSource.MixerHostTime, frames));
            left.AddRange(converter.Left[..frames].ToArray());
            if (right)
            {
                rightList.AddRange(converter.Right[..frames].ToArray());
            }
        }

        rightOutput = [.. rightList];
        return [.. left];
    }

    /// <summary>The converter's reported priming frames.</summary>
    /// <param name="Leading">Leading frames.</param>
    /// <param name="Trailing">Trailing frames.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Priming(int Leading, int Trailing);

    /// <summary>One render request Chromium received.</summary>
    /// <param name="SampleTime">The sample time it was given.</param>
    /// <param name="Frames">The frames it was asked for.</param>
    /// <param name="Host">The host time it was given.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Request(double SampleTime, uint Frames, ulong Host);

    /// <summary>Fake Chromium render callbacks whose signal is indexed by the sample time Chromium is given.</summary>
    /// <summary>
    /// One test's fake Chromium stream source: the selected signal, pulled exactly as the redirection pulls Chromium's render
    /// callback, and the requests it received.
    /// </summary>
    /// <summary>
    /// What a failing allocation window shows: the pulls that allocated and how much, and the runtime's own events (JIT and
    /// tiered compilation, type and assembly loads, GC) in time order between each window's start and end marks, so a
    /// one-time runtime step can be told from an allocation in the converter.
    /// </summary>
    private sealed class AllocationEvidence : EventListener
    {
        private const string RuntimeSource = "Microsoft-Windows-DotNETRuntime";

        // GC (0x1), Loader (0x8), Jit (0x10), Compilation (0x1000000000, tiered compilation) and TypeDiagnostic (0x8000000000).
        private const long RuntimeKeywords = 0x1 | 0x8 | 0x10 | 0x10_0000_0000 | 0x80_0000_0000;

        // Over the runtime's 100 KB allocation-tick threshold: allocating it raises a GC allocation tick event.
        private const int FenceBytes = 256 * 1024;

        // The types every pull runs through: a compilation of one of their methods during a window means the path has not
        // settled.
        private static readonly string[] PullPath =
        [
            typeof(StreamRateConverter).FullName!,
            typeof(RedirectedStream).FullName!,
            typeof(AudioToolbox).FullName!,
            typeof(RenderBufferList).FullName!,
            typeof(MixerHarness).FullName + "+FakeChromiumStreams",
            typeof(MixerHarness).FullName + "+StreamToolbox",
            typeof(FakeSource).FullName!,
        ];

        // How long the end of a window waits for the runtime's events from it, which arrive on the listener's own thread.
        private static readonly TimeSpan EventDelivery = TimeSpan.FromSeconds(5);

        private readonly ConcurrentQueue<EventWrittenEventArgs> _events = new();
        private readonly List<string> _windows = [];
        private readonly long[] _pulls = new long[10000];
        private WindowMarks? _marks;
        private int _window;
        private int _pullPathCompilations;
        private int _compilationsAtBegin;
        private long _latestRuntimeEvent;
        private long _lastEnd;

        private AllocationEvidence()
        {
        }

        /// <summary>
        /// Gets a value indicating whether the last window's runtime events all arrived and none of them compiled a method
        /// of the pull path.
        /// </summary>
        internal bool Settled { get; private set; }

        public override void Dispose()
        {
            _marks?.Dispose();
            base.Dispose();
        }

        internal static AllocationEvidence Start()
        {
            var evidence = new AllocationEvidence();
            evidence._marks = new WindowMarks();
            return evidence;
        }

        internal long[] BeginWindow()
        {
            _compilationsAtBegin = Volatile.Read(ref _pullPathCompilations);
            _marks?.Begin(_window);
            Array.Clear(_pulls);
            return _pulls;
        }

        internal void EndWindow(long allocated)
        {
            _marks?.End(_window, allocated);

            // The runtime's events arrive in time order on the listener's thread, so once one stamped after the window's end
            // mark has arrived, all of the window's have. A large array's allocation tick is one, whatever else runs.
            long ended = Volatile.Read(ref _lastEnd);
            _ = GC.AllocateUninitializedArray<byte>(FenceBytes);
            bool delivered = SpinWait.SpinUntil(() => Volatile.Read(ref _latestRuntimeEvent) >= ended, EventDelivery);
            int compilations = Volatile.Read(ref _pullPathCompilations) - _compilationsAtBegin;
            Settled = delivered && compilations == 0;
            string[] allocating = [.. _pulls.Select((bytes, pull) => (bytes, pull)).Where(entry => entry.bytes != 0).Select(entry => string.Create(CultureInfo.InvariantCulture, $"pull {entry.pull}: {entry.bytes} bytes"))];
            _windows.Add(string.Create(CultureInfo.InvariantCulture, $"window {_window}: {allocated} bytes{(allocating.Length == 0 ? string.Empty : "; " + string.Join(", ", allocating))}; pull path compiled {compilations} times{(delivered ? string.Empty : "; its events did not all arrive")}"));
            _window++;
        }

        internal string Describe()
        {
            EventWrittenEventArgs[] events = [.. _events.OrderBy(written => written.TimeStamp)];
            var lines = new List<string>(_windows) { string.Create(CultureInfo.InvariantCulture, $"runtime events received: {events.Length}, in time order (window marks included):") };
            lines.AddRange(events.Select(Line));
            return string.Join('\n', lines);
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (string.Equals(eventSource.Name, RuntimeSource, StringComparison.Ordinal))
            {
                EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)RuntimeKeywords);
            }
            else if (string.Equals(eventSource.Name, WindowMarks.SourceName, StringComparison.Ordinal))
            {
                EnableEvents(eventSource, EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            _events.Enqueue(eventData);
            long stamp = eventData.TimeStamp.ToUniversalTime().Ticks;
            if (!string.Equals(eventData.EventSource.Name, RuntimeSource, StringComparison.Ordinal))
            {
                if (string.Equals(eventData.EventName, nameof(WindowMarks.End), StringComparison.Ordinal))
                {
                    Volatile.Write(ref _lastEnd, stamp);
                }

                return;
            }

            if (string.Equals(eventData.EventName, "MethodLoadVerbose_V2", StringComparison.Ordinal)
                && eventData.PayloadNames?.IndexOf("MethodNamespace") is int at and >= 0
                && eventData.Payload?[at] is string type
                && Array.Exists(PullPath, path => type.StartsWith(path, StringComparison.Ordinal)))
            {
                _ = Interlocked.Increment(ref _pullPathCompilations);
            }

            long latest;
            do
            {
                latest = Volatile.Read(ref _latestRuntimeEvent);
            }
            while (stamp > latest && Interlocked.CompareExchange(ref _latestRuntimeEvent, stamp, latest) != latest);
        }

        private static string Line(EventWrittenEventArgs written)
        {
            string payload = written.PayloadNames is { } names && written.Payload is { } values
                ? string.Join(", ", names.Zip(values, (name, value) => name + "=" + System.Convert.ToString(value, CultureInfo.InvariantCulture)))
                : string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"{written.TimeStamp:HH:mm:ss.ffffff} {written.EventName} {payload}");
        }
    }

    /// <summary>The start and end of each measured window, in the same event stream as the runtime's events.</summary>
    [EventSource(Name = SourceName)]
    private sealed class WindowMarks : EventSource
    {
        internal const string SourceName = "Denice-Tests-AllocationWindows";

        [Event(1, Level = EventLevel.Informational)]
        public void Begin(int window) => WriteEvent(1, window);

        [Event(2, Level = EventLevel.Informational)]
        public void End(int window, long allocated) => WriteEvent(2, window, allocated);
    }

    private sealed class FakeSource
    {
        internal const ulong MixerHostTime = 123456789;

        private readonly FakeChromiumStreams _chromium = new();

        internal FakeSource() => Selected = Silence;

        internal RenderFunction Sine { get; } = (time, buffers, channels, frames) => Fill(time, buffers, channels, frames, n => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * n / SourceRate)));

        internal RenderFunction Ramp { get; } = (time, buffers, channels, frames) => Fill(time, buffers, channels, frames, n => (float)(0.5 * (n + 1) / SourceRate));

        internal RenderFunction Silence { get; } = (time, buffers, channels, frames) => Fill(time, buffers, channels, frames, _ => 0f);

        internal RenderFunction PerChannelConstant { get; } = (time, buffers, channels, frames) =>
        {
            for (int channel = 0; channel < channels; channel++)
            {
                buffers.Channel(channel)[..frames].Fill(0.1f * (channel + 1));
            }

            return 0;
        };

        internal RenderFunction Failing { get; } = (time, buffers, channels, frames) =>
        {
            _ = Fill(time, buffers, channels, frames, _ => 0.9f);
            return -1;
        };

        internal List<Request> Requests { get; } = [];

        internal bool Recording { get; set; } = true;

        private RenderFunction Selected { get; set; }

        /// <summary>Begins the test's layer, on which the redirection pulls this source.</summary>
        internal TestLayer Begin() => BeginCoreAudio(_chromium);

        internal void Select(RenderFunction source)
        {
            Selected = source;
            Requests.Clear();
        }

        internal RedirectedStream Stream(double rate, int channels, uint[] labels)
        {
            var stream = new RedirectedStream(new AudioUnitReference(1));
            stream.Format = new OutputUnitFormat(rate, 0x29, (uint)channels, 32);
            stream.ChannelLabels = labels;
            _chromium.Connect(stream, Dispatch);
            return stream;
        }

        private static int Fill(AudioCycleTime time, RenderBufferList buffers, int channels, int frames, Func<double, float> signal)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                Span<float> samples = buffers.Channel(channel);
                for (int frame = 0; frame < frames; frame++)
                {
                    samples[frame] = signal(time.SampleTime.GetValueOrDefault() + frame);
                }
            }

            return 0;
        }

        private int Dispatch(AudioCycleTime time, RenderBufferList buffers, int channels, int frames)
        {
            if (Recording)
            {
                Requests.Add(new Request(time.SampleTime.GetValueOrDefault(), (uint)frames, time.HostTime));
            }

            return Selected(time, buffers, channels, frames);
        }
    }
}
