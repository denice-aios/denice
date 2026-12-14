// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Hardware-encoder selection against a GStreamer with no encoders: only a factory whose fixed device is the input
/// context's device is chosen, every other candidate is released, and an encoder that does not answer with the input
/// context (a CPU fallback) is rejected. Not hardware tests.
/// </summary>
public sealed class GstHardwareEncoderTests
{
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeGstMedia _media = new();

    [Fact]
    public void TheFirstFactoryFixedToTheInputDeviceIsSelectedAndGivenTheSharedContext()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);
        using var releases = Releases(encoder);

        encoder.FactoryName.Should().Be("nvcudah264enc");
        _media.Calls.Should().Equal(
            "Factories " + GstHardwareEncoder.InputCaps(64, 48, 60),
            "Create nvh264enc from libgstnvcodec.so as hardware-video-encoder",
            "Create nvcudah264enc from libgstnvcodec.so as hardware-video-encoder",
            "Share 7000 with hardware-video-encoder",
            "RefSink hardware-video-encoder");
        _media.Released.Should().Equal(["hardware-video-encoder"], "the writable-device candidate is released");
    }

    [Fact]
    public void AFactoryFixedToAnotherDeviceIsSkipped()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        _media.FixedDevices["nvh264enc"] = 1;

        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);

        using var releases = Releases(encoder);

        encoder.FactoryName.Should().Be("nvcudah264enc");
    }

    [Fact]
    public void NoFactoryOnTheInputDeviceIsNotSupported()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        _media.FixedDevices.Clear();

        Action create = () => GstHardwareEncoder.Create(cuda, 64, 48, 60);

        create.Should().Throw<NotSupportedException>().WithMessage("No packaged hardware H.264 encoder accepts RGBA CUDA memory on the compositor device.");
        _media.Released.Should().HaveCount(2);
        _media.Calls.Should().NotContain(call => call.StartsWith("Share", StringComparison.Ordinal));
    }

    [Fact]
    public void AnInputContextWithoutADeviceIsNotSupported()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        _media.ContextDevice = null;

        Action create = () => GstHardwareEncoder.Create(cuda, 64, 48, 60);

        create.Should().Throw<NotSupportedException>().WithMessage("The input CUDA context did not identify its device.");
        _media.Calls.Should().NotContain(call => call.StartsWith("Create", StringComparison.Ordinal));
    }

    [Fact]
    public void TheEncoderMustAnswerWithTheInputContext()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);
        using var releases = Releases(encoder);

        Action require = () => encoder.RequireContext(cuda);

        require.Should().NotThrow();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x7777)]
    public void AnEncoderOnAnotherContextIsACpuFallbackAndIsRejected(long context)
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);
        using var releases = Releases(encoder);
        _media.AnsweredContext = (nint)context;

        Action require = () => encoder.RequireContext(cuda);

        require.Should().Throw<NotSupportedException>().WithMessage("The selected encoder does not share the input CUDA context; CPU fallback is rejected.");
    }

    [Fact]
    public void AnEncoderThatDoesNotAnswerItsContextQueryIsRejected()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);
        using var releases = Releases(encoder);
        _media.AnswersContextQuery = false;

        Action require = () => encoder.RequireContext(cuda);

        require.Should().Throw<NotSupportedException>().WithMessage("The selected encoder did not report its active CUDA context.");
    }

    [Fact]
    public void TheInputCapsAreRgbaCudaMemoryAtSixtyFramesProgressive() =>
        GstHardwareEncoder.InputCaps(1024, 768, 60).Should().Be("video/x-raw(memory:CUDAMemory),format=RGBA,width=1024,height=768,framerate=60/1,interlace-mode=progressive");

    [Fact]
    public void ReleasingReleasesTheElementOnce()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(new FakeCudaDriver()).Use<IGstMedia>(_media);
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        GstHardwareEncoder encoder = GstHardwareEncoder.Create(cuda, 64, 48, 60);
        _media.Released.Clear();

        encoder.Release();
        encoder.Release();

        _media.Released.Should().ContainSingle();
        Action element = () => _ = encoder.Element;
        element.Should().Throw<ObjectDisposedException>();
    }

    // The encoder's element is released when the test's scope ends, as the recording graph releases it.
    private static EncoderRelease Releases(GstHardwareEncoder encoder) => new(encoder);

    /// <summary>Releases an encoder when a test's scope ends.</summary>
    /// <param name="encoder">The encoder.</param>
    private sealed class EncoderRelease(GstHardwareEncoder encoder) : IDisposable
    {
        public void Dispose() => encoder.Release();
    }
}
