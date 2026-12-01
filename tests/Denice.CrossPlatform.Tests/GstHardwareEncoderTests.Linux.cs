// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Recording;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Hardware-encoder selection against a GStreamer with no encoders: only a factory whose fixed device is the input
/// context's device is chosen, every other candidate is released, and an encoder that does not answer with the input
/// context (a CPU fallback) is rejected. Not hardware tests.
/// </summary>
public sealed class GstHardwareEncoderTests : IDisposable
{
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeGstMedia _media = new();
    private readonly LinuxGpuContext _graphics;
    private readonly LinuxCudaContext _cuda;

    public GstHardwareEncoderTests()
    {
        _graphics = _egl.Open();
        _cuda = LinuxCudaContext.Create(_graphics, new FakeCudaDriver());
    }

    public void Dispose()
    {
        _cuda.Dispose();
        _graphics.Dispose();
        _egl.Dispose();
    }

    [Fact]
    public void TheFirstFactoryFixedToTheInputDeviceIsSelectedAndGivenTheSharedContext()
    {
        using GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);

        encoder.FactoryName.Should().Be("nvcudah264enc");
        _media.Calls.Should().Equal(
            "Factories " + GstHardwareEncoder.InputCaps(64, 48),
            "Create nvh264enc from libgstnvcodec.so as hardware-video-encoder",
            "Create nvcudah264enc from libgstnvcodec.so as hardware-video-encoder",
            "Share 7000 with hardware-video-encoder",
            "RefSink hardware-video-encoder");
        _media.Released.Should().Equal(["hardware-video-encoder"], "the writable-device candidate is released");
    }

    [Fact]
    public void AFactoryFixedToAnotherDeviceIsSkipped()
    {
        _media.FixedDevices["nvh264enc"] = 1;

        using GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);

        encoder.FactoryName.Should().Be("nvcudah264enc");
    }

    [Fact]
    public void NoFactoryOnTheInputDeviceIsNotSupported()
    {
        _media.FixedDevices.Clear();

        Action create = () => GstHardwareEncoder.Create(_media, _cuda, 64, 48);

        create.Should().Throw<NotSupportedException>().WithMessage("No packaged hardware H.264 encoder accepts RGBA CUDA memory on the compositor device.");
        _media.Released.Should().HaveCount(2);
        _media.Calls.Should().NotContain(call => call.StartsWith("Share", StringComparison.Ordinal));
    }

    [Fact]
    public void AnInputContextWithoutADeviceIsNotSupported()
    {
        _media.ContextDevice = null;

        Action create = () => GstHardwareEncoder.Create(_media, _cuda, 64, 48);

        create.Should().Throw<NotSupportedException>().WithMessage("The input CUDA context did not identify its device.");
        _media.Calls.Should().NotContain(call => call.StartsWith("Create", StringComparison.Ordinal));
    }

    [Fact]
    public void TheEncoderMustAnswerWithTheInputContext()
    {
        using GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);

        Action require = () => encoder.RequireContext(_cuda);

        require.Should().NotThrow();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x7777)]
    public void AnEncoderOnAnotherContextIsACpuFallbackAndIsRejected(long context)
    {
        using GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);
        _media.AnsweredContext = (nint)context;

        Action require = () => encoder.RequireContext(_cuda);

        require.Should().Throw<NotSupportedException>().WithMessage("The selected encoder does not share the input CUDA context; CPU fallback is rejected.");
    }

    [Fact]
    public void AnEncoderThatDoesNotAnswerItsContextQueryIsRejected()
    {
        using GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);
        _media.AnswersContextQuery = false;

        Action require = () => encoder.RequireContext(_cuda);

        require.Should().Throw<NotSupportedException>().WithMessage("The selected encoder did not report its active CUDA context.");
    }

    [Fact]
    public void TheInputCapsAreRgbaCudaMemoryAtSixtyFramesProgressive() =>
        GstHardwareEncoder.InputCaps(1024, 768).Should().Be("video/x-raw(memory:CUDAMemory),format=RGBA,width=1024,height=768,framerate=60/1,interlace-mode=progressive");

    [Fact]
    public void DisposingReleasesTheElementOnce()
    {
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(_media, _cuda, 64, 48);
        _media.Released.Clear();

        encoder.Dispose();
        encoder.Dispose();

        _media.Released.Should().ContainSingle();
        Action element = () => _ = encoder.Element;
        element.Should().Throw<ObjectDisposedException>();
    }
}
