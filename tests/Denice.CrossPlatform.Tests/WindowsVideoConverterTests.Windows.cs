// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The NV12 converter's own logic against a device and video processor with no GPU: the letterbox rectangle, reusing the
/// processor until the input size changes, refusing unusable formats, and submitting the conversion into the encoder's
/// pooled texture without making one or waiting for it
/// (the window's frame signal says when it has finished). Not hardware tests: they run on every Windows leg. Each test
/// fakes the GPU on its own layer (<see cref="Fake"/>).
/// </summary>
public sealed class WindowsVideoConverterTests
{
    private readonly FakeGraphicsAdapters _gpu = new();
    private readonly FakeGpuDevice _device;

    public WindowsVideoConverterTests()
    {
        _device = _gpu.NewDevice();
    }

    private FakeVideoProcessor Processor => _device.Processor;

    [Theory]
    [InlineData(1920, 1080, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(1000, 1000, 1280, 720, 280, 0, 1000, 720)]
    [InlineData(1280, 1024, 1280, 720, 190, 0, 1090, 720)]
    [InlineData(640, 200, 1280, 720, 0, 160, 1280, 560)]
    [InlineData(1024, 768, 1024, 768, 0, 0, 1024, 768)]
    [InlineData(1025, 769, 1024, 768, 0, 0, 1023, 768)]
    public void TheLetterboxCentresTheWholeInputWithoutChangingItsShape(int inputWidth, int inputHeight, int width, int height, int left, int top, int right, int bottom) =>
        WindowsVideoConverter.Letterbox((uint)inputWidth, (uint)inputHeight, (uint)width, (uint)height).Should().Be(new VideoRect(left, top, right, bottom));

    [Theory]
    [InlineData(0, 720)]
    [InlineData(1280, 0)]
    [InlineData(1281, 720)]
    [InlineData(1280, 721)]
    public void TheEncoderSizeMustBePositiveAndEven(int width, int height)
    {
        using TestLayer t = Fake();
        Action create = () => WindowsVideoConverter.Create(_device.State, (uint)width, (uint)height).Dispose();

        create.Should().Throw<ArgumentException>().WithMessage("NV12 encoding requires positive even dimensions.*");
    }

    [Fact]
    public void AConversionDescribesConfiguresAndConvertsIntoTheGivenTexture()
    {
        using TestLayer t = Fake();
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device.State, 1280, 720);
        FakeGpuTexture source = _gpu.NewTexture(1000, 1000, GpuFormat.Rgba8);
        FakeGpuTexture converted = _gpu.NewTexture(1280, 720, GpuFormat.Nv12);

        converter.Convert(source.State, converted.State);

        Processor.Described.Should().Equal(new FakeVideoProcessor.Description(1000, 1000, 1280, 720));
        Processor.Configured.Should().Equal(new FakeVideoProcessor.Configuration(new VideoRect(0, 0, 1000, 1000), new VideoRect(280, 0, 1000, 720), new VideoRect(0, 0, 1280, 720)));
        _device.Created.Should().BeEmpty("the encoder's pool owns the NV12 textures");
        Processor.Conversions.Should().Equal(new FakeVideoProcessor.Conversion(source, converted));
        _device.CreatedFences.Should().BeEmpty("the conversion is submitted, not waited for");
        converted.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void TheProcessorIsDescribedAgainOnlyWhenTheInputSizeChanges()
    {
        using TestLayer t = Fake();
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device.State, 1280, 720);

        FakeGpuTexture wide = _gpu.NewTexture(1920, 1080, GpuFormat.Rgba8);
        FakeGpuTexture narrow = _gpu.NewTexture(800, 600, GpuFormat.Rgba8);
        FakeGpuTexture target = _gpu.NewTexture(1280, 720, GpuFormat.Nv12);

        converter.Convert(wide.State, target.State);
        converter.Convert(wide.State, target.State);
        converter.Convert(narrow.State, target.State);

        Processor.Described.Should().Equal(new FakeVideoProcessor.Description(1920, 1080, 1280, 720), new FakeVideoProcessor.Description(800, 600, 1280, 720));
        Processor.Configured.Should().HaveCount(2);
        Processor.Conversions.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AnUnusableFormatIsRefusedAndTheNextFrameDescribesTheProcessorAgain(bool input, bool output)
    {
        using TestLayer t = Fake();
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device.State, 1280, 720);
        Processor.InputSupported = input;
        Processor.Nv12Supported = output;

        FakeGpuTexture frame = _gpu.NewTexture(1280, 720, GpuFormat.Rgba8);
        FakeGpuTexture target = _gpu.NewTexture(1280, 720, GpuFormat.Nv12);
        Action convert = () => converter.Convert(frame.State, target.State);

        convert.Should().Throw<PlatformNotSupportedException>().WithMessage("The hardware video processor cannot convert the composition format to NV12.");
        Processor.Configured.Should().BeEmpty();
        Processor.Conversions.Should().BeEmpty();

        Processor.InputSupported = true;
        Processor.Nv12Supported = true;
        converter.Convert(frame.State, target.State);
        Processor.Described.Should().HaveCount(2);
    }

    [Fact]
    public void AProcessorFailureLeavesTheTargetToItsOwner()
    {
        using TestLayer t = Fake();
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device.State, 1280, 720);
        Processor.ConvertFailure = new InvalidOperationException("blt failed");

        FakeGpuTexture frame = _gpu.NewTexture(1280, 720, GpuFormat.Rgba8);
        FakeGpuTexture target = _gpu.NewTexture(1280, 720, GpuFormat.Nv12);
        Action convert = () => converter.Convert(frame.State, target.State);

        convert.Should().Throw<InvalidOperationException>().WithMessage("blt failed");
        target.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void DisposeReleasesTheProcessorButNotTheBorrowedDevice()
    {
        using TestLayer t = Fake();
        WindowsVideoConverter.Create(_device.State, 1280, 720).Dispose();

        Processor.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse();
    }

    /// <summary>Begins the test's layer with this test's GPU.</summary>
    private TestLayer Fake() => _gpu.Use(TestLookup.Begin(Unfaked.Fail));
}
