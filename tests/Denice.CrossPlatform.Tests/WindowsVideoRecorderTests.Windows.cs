// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using FluentAssertions;
using SharpGen.Runtime;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows recorder's own logic against a sink writer, device and session with no encoder: the stream order and the
/// hardware-encoder requirement, increasing frame slots, held-frame fill, the eight-sample capacity with its ten-second
/// timeout on a fake clock, the owning thread, empty recordings, and the audio error wording. Not hardware tests: they run
/// on every Windows leg.
/// </summary>
public sealed class WindowsVideoRecorderTests : IDisposable
{
    private const string Destination = @"C:\recordings\out.mp4";
    private readonly PacingClock _clock = new();
    private readonly FakeGpuDevice _device = new();
    private readonly FakeMediaSession _session = new();
    private readonly FakeSinkWriter _writer = new();
    private readonly FakeGpuTexture _presentation = FakeGpuTexture.Create(64, 48, GpuFormat.Rgba8);

    public WindowsVideoRecorderTests()
    {
        _device.ProtectMultithreaded();
    }

    private FakeVideoProcessor Processor => _device.Processor;

    public void Dispose()
    {
        _presentation.Dispose();
        _writer.Dispose();
        _session.Dispose();
        _device.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void StartingAddsVideoThenAudioBeginsWritingAndRequiresTheHardwareEncoder()
    {
        using WindowsVideoRecorder recorder = Create();

        _writer.Path.Should().Be(Destination);
        _writer.Calls.Should().Equal("AddVideoStream", "AddAudioStream", "BeginWriting", "DescribeEncoder");
        _writer.VideoFormat.Should().Be(new FakeSinkWriter.VideoStreamFormat(64, 48, 60));
        _writer.AudioFormat.Should().Be(new FakeSinkWriter.AudioStreamFormat(48_000, 2));
        _writer.DescribedStream.Should().Be(FakeSinkWriter.VideoStream);
        recorder.HardwareEncoder.Should().Be("fake-hardware-encoder");
        recorder.OriginTimestamp.Should().Be(_clock.GetTimestamp());
        _writer.Slots!.CurrentCount.Should().Be(WindowsVideoRecorder.Capacity);
    }

    [Fact]
    public void ASoftwareEncoderFailsTheStartAndReleasesEverything()
    {
        _writer.Selection = new EncoderSelection(true, string.Empty);

        Action create = () => Create();

        create.Should().Throw<PlatformNotSupportedException>().WithMessage("Media Foundation selected a software H.264 encoder.");
        _writer.IsDisposed.Should().BeTrue();
        Processor.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void ATransformThatIsNoVideoEncoderFailsTheStart()
    {
        _writer.Selection = new EncoderSelection(false, string.Empty);

        Action create = () => Create();

        create.Should().Throw<PlatformNotSupportedException>().WithMessage("Media Foundation did not select the requested video encoder.");
    }

    [Fact]
    public void ADeviceWithoutMultithreadProtectionIsRefusedBeforeAnyWriterExists()
    {
        bool writerCreated = false;
        using var unprotected = new FakeGpuDevice();

        Action create = () => WindowsVideoRecorder.Create(Destination, unprotected, 64, 48, _clock, () => _session, (_, _, _) =>
        {
            writerCreated = true;
            return _writer;
        });

        create.Should().Throw<InvalidOperationException>().WithMessage("Media Foundation requires the shared D3D11 device to be multithread protected.");
        writerCreated.Should().BeFalse();
        _session.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AnAacTrackThatCannotBeCreatedFailsTheStartWithItsName()
    {
        _writer.AudioStreamFailure = new SharpGenException(Result.Fail);

        Action create = () => Create();

        create.Should().Throw<IOException>().WithMessage("Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): *");
        _writer.Calls.Should().NotContain("BeginWriting");
        _writer.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void MissedSlotsRepeatThePreviousImageAtTheirOwnTimes()
    {
        using WindowsVideoRecorder recorder = Create();

        recorder.AppendVideo(_presentation, 0);
        recorder.AppendVideo(_presentation, 3);

        IGpuTexture first = Processor.Conversions[0].Destination;
        IGpuTexture second = Processor.Conversions[1].Destination;
        _writer.Video.Select(sample => sample.Texture).Should().Equal(first, first, first, second);
        _writer.Video.Select(sample => sample.Time).Should().Equal(0L, 166_666L, 333_333L, 500_000L);
        _writer.Video.Select(sample => sample.Duration).Should().Equal(166_666L, 166_667L, 166_667L, 166_666L);
        _writer.Video.Should().OnlyContain(sample => sample.Stream == FakeSinkWriter.VideoStream);
        recorder.FramesWritten.Should().Be(4);
        first.Should().BeOfType<FakeGpuTexture>().Which.IsDisposed.Should().BeTrue("the held image is released once a newer one replaces it");
        second.Should().BeOfType<FakeGpuTexture>().Which.IsDisposed.Should().BeFalse();
        Processor.Conversions.Should().OnlyContain(conversion => ReferenceEquals(conversion.Source, _presentation));
    }

    [Fact]
    public void FrameSlotsMustNotGoBackwardsAndNoFrameFollowsTheFinish()
    {
        using WindowsVideoRecorder recorder = Create();
        recorder.AppendVideo(_presentation, 0);
        recorder.AppendVideo(_presentation, 3);

        Action backwards = () => recorder.AppendVideo(_presentation, 2);

        backwards.Should().Throw<InvalidOperationException>().WithMessage("Video recording received a non-monotonic frame or was already finalized.");
        recorder.Finish();
        ((Action)(() => recorder.AppendVideo(_presentation, 10))).Should().Throw<InvalidOperationException>().WithMessage("Video recording received a non-monotonic frame or was already finalized.");
    }

    [Fact]
    public void TheEncoderHoldsAtMostEightSamplesAndTenSecondsWithoutAReleaseFailsTheFrame()
    {
        _writer.RetainsSamples = true;
        using WindowsVideoRecorder recorder = Create();
        for (int frame = 0; frame < WindowsVideoRecorder.Capacity; frame++)
        {
            recorder.AppendVideo(_presentation, frame);
        }

        Thread timeout = OnAnotherThread(() => _clock.Advance(TimeSpan.FromSeconds(10)));
        Action ninth = () => recorder.AppendVideo(_presentation, WindowsVideoRecorder.Capacity);

        ninth.Should().Throw<IOException>().WithMessage("The hardware encoder retained all eight GPU video samples for ten seconds.");
        timeout.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();
        recorder.FramesWritten.Should().Be(WindowsVideoRecorder.Capacity);
        Processor.Conversions.Should().HaveCount(WindowsVideoRecorder.Capacity, "capacity is reserved before a conversion texture is allocated");
    }

    [Fact]
    public void ASampleTheEncoderReleasesLetsTheWaitingFrameThrough()
    {
        _writer.RetainsSamples = true;
        using WindowsVideoRecorder recorder = Create();
        for (int frame = 0; frame < WindowsVideoRecorder.Capacity; frame++)
        {
            recorder.AppendVideo(_presentation, frame);
        }

        Thread release = OnAnotherThread(() => _writer.ReleaseRetained(1));
        recorder.AppendVideo(_presentation, WindowsVideoRecorder.Capacity);

        release.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();
        recorder.FramesWritten.Should().Be(WindowsVideoRecorder.Capacity + 1);
    }

    [Fact]
    public void AFailedConversionReturnsItsReservedSlot()
    {
        using WindowsVideoRecorder recorder = Create();
        Processor.ConvertFailure = new IOException("blt failed");

        Action append = () => recorder.AppendVideo(_presentation, 0);

        append.Should().Throw<IOException>().WithMessage("blt failed");
        _writer.Slots!.CurrentCount.Should().Be(WindowsVideoRecorder.Capacity);
        recorder.FramesWritten.Should().Be(0);
    }

    [Fact]
    public void TheRecorderRefusesEveryCallFromAnotherThread()
    {
        using WindowsVideoRecorder recorder = Create();
        Exception?[] failures = [];

        var other = new Thread(() => failures =
        [
            Record.Exception(() => recorder.AppendVideo(_presentation, 0)),
            Record.Exception(recorder.Finish),
            Record.Exception(recorder.BeginAudioStream),
            Record.Exception(recorder.EndAudioStream),
            Record.Exception(recorder.Dispose),
        ]) { IsBackground = true };
        other.Start();

        other.Join(TimeSpan.FromSeconds(30)).Should().BeTrue();
        failures.Should().HaveCount(5).And.OnlyContain(failure => failure is InvalidOperationException && failure.Message == "Media Foundation recording must remain on its owning thread.");
        _writer.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void ARecordingWithNoVideoFrameIsRefused()
    {
        using WindowsVideoRecorder recorder = Create();

        Action finish = recorder.Finish;

        finish.Should().Throw<IOException>().WithMessage("The hardware encoder accepted no video frames.");
        _writer.Finalized.Should().BeFalse();
    }

    [Fact]
    public void FinishEndsBothSegmentsAndFinalizesOnce()
    {
        WindowsVideoRecorder recorder = Create();
        recorder.AppendVideo(_presentation, 0);

        recorder.Finish();
        recorder.Finish();
        recorder.Dispose();

        _writer.EndedSegments.Should().BeEquivalentTo(new[] { FakeSinkWriter.AudioStream, FakeSinkWriter.VideoStream });
        _writer.Finalized.Should().BeTrue();
        _writer.Audio.Should().NotBeEmpty("the video's time is recorded as known silence while no browser stream plays");
        _writer.IsDisposed.Should().BeTrue();
        Processor.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse("the compositor's device is borrowed");
    }

    [Fact]
    public void AudioIsWrittenAtItsTimelinePositionAndARejectionNamesMediaFoundation()
    {
        short[] samples = new short[1024];

        WindowsVideoRecorder.WriteAudioSamples(_writer, FakeSinkWriter.AudioStream, samples, 480, 48_000);

        _writer.Audio.Should().Equal(new FakeSinkWriter.AudioSample(FakeSinkWriter.AudioStream, 960, 10_000_000, 100_000));
        _writer.AudioFailure = new SharpGenException(Result.Fail);
        Action rejected = () => WindowsVideoRecorder.WriteAudioSamples(_writer, FakeSinkWriter.AudioStream, samples, 480, 0);
        rejected.Should().Throw<IOException>().WithMessage("Media Foundation rejected recorded audio: *");
    }

    [Theory]
    [InlineData(0L, 60, 0L)]
    [InlineData(1L, 60, 166_666L)]
    [InlineData(59L, 60, 9_833_333L)]
    [InlineData(60L, 60, 10_000_000L)]
    [InlineData(48_000L, 48_000, 10_000_000L)]
    [InlineData(1L, 48_000, 208L)]
    public void ATimelinePositionIsItsMediaTimeInWhole100NanosecondUnits(long position, int rate, long expected) =>
        WindowsVideoRecorder.SampleTime(position, rate).Should().Be(expected);

    /// <summary>Runs an action on a background thread once the recorder has armed its ten-second capacity timeout.</summary>
    private Thread OnAnotherThread(Action action)
    {
        var thread = new Thread(() =>
        {
            if (_clock.TimeoutArmed.Wait(TimeSpan.FromSeconds(30)))
            {
                action();
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return thread;
    }

    private WindowsVideoRecorder Create() =>
        WindowsVideoRecorder.Create(Destination, _device, 64, 48, _clock, () => _session, (path, device, slots) =>
        {
            device.Should().BeSameAs(_device);
            _writer.Path = path;
            _writer.Slots = slots;
            return _writer;
        });
}
