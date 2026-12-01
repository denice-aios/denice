// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The NV12 converter's own logic against a device and video processor with no GPU: the letterbox rectangle, reusing the
/// processor until the input size changes, refusing unusable formats, and the ten-second completion deadline on a fake
/// clock. Not hardware tests: they run on every Windows leg.
/// </summary>
public sealed class WindowsVideoConverterTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new();
    private readonly FakeGpuDevice _device = new();

    private FakeVideoProcessor Processor => _device.Processor;

    public void Dispose() => _device.Dispose();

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
        Action create = () => WindowsVideoConverter.Create(_device, (uint)width, (uint)height, _clock).Dispose();

        create.Should().Throw<ArgumentException>().WithMessage("NV12 encoding requires positive even dimensions.*");
    }

    [Fact]
    public void AConversionDescribesConfiguresAndReturnsANewNv12Texture()
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);
        using var source = FakeGpuTexture.Create(1000, 1000, GpuFormat.Rgba8);

        using IGpuTexture converted = converter.Convert(source);

        Processor.Described.Should().Equal(new FakeVideoProcessor.Description(1000, 1000, 1280, 720));
        Processor.Configured.Should().Equal(new FakeVideoProcessor.Configuration(new VideoRect(0, 0, 1000, 1000), new VideoRect(280, 0, 1000, 720), new VideoRect(0, 0, 1280, 720)));
        converted.Layout.Should().Be(new GpuTextureLayout(1280, 720, GpuFormat.Nv12, 1, 1, 1));
        _device.CreatedUses.Single().Should().Be(GpuTextureUse.RenderTarget);
        Processor.Conversions.Should().Equal(new FakeVideoProcessor.Conversion(source, converted));
        _device.CreatedFences.Single().Signals.Should().Be(1);
        _device.CreatedFences.Single().IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void TheProcessorIsDescribedAgainOnlyWhenTheInputSizeChanges()
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);

        using var wide = FakeGpuTexture.Create(1920, 1080, GpuFormat.Rgba8);
        using var narrow = FakeGpuTexture.Create(800, 600, GpuFormat.Rgba8);

        converter.Convert(wide).Dispose();
        converter.Convert(wide).Dispose();
        converter.Convert(narrow).Dispose();

        Processor.Described.Should().Equal(new FakeVideoProcessor.Description(1920, 1080, 1280, 720), new FakeVideoProcessor.Description(800, 600, 1280, 720));
        Processor.Configured.Should().HaveCount(2);
        _device.Created.Should().HaveCount(3, "each frame gets its own NV12 texture, never overwritten after submission");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AnUnusableFormatIsRefusedAndTheNextFrameDescribesTheProcessorAgain(bool input, bool output)
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);
        Processor.InputSupported = input;
        Processor.Nv12Supported = output;

        using var frame = FakeGpuTexture.Create(1280, 720, GpuFormat.Rgba8);
        Action convert = () => converter.Convert(frame);

        convert.Should().Throw<PlatformNotSupportedException>().WithMessage("The hardware video processor cannot convert the composition format to NV12.");
        Processor.Configured.Should().BeEmpty();
        _device.Created.Should().BeEmpty();

        Processor.InputSupported = true;
        Processor.Nv12Supported = true;
        converter.Convert(frame).Dispose();
        Processor.Described.Should().HaveCount(2);
    }

    [Fact]
    public void AConversionThatDoesNotCompleteInTenSecondsFailsAndReleasesItsTexture()
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);
        using var fence = new FakeGpuFence { OnPoll = () => _clock.Advance(TimeSpan.FromSeconds(1)) };
        fence.Returns(1);
        _device.Fences = () => fence;

        using var frame = FakeGpuTexture.Create(1280, 720, GpuFormat.Rgba8);
        Action convert = () => converter.Convert(frame);

        convert.Should().Throw<IOException>().WithMessage("GPU video conversion did not complete within ten seconds.");
        fence.Polls.Should().Be(10);
        _device.Created.Single().IsDisposed.Should().BeTrue();
        fence.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AFailedCompletionQueryFailsTheConversionAndReleasesItsTexture()
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);
        using var fence = new FakeGpuFence();
        fence.Returns(unchecked((int)0x887A0005));
        _device.Fences = () => fence;

        using var frame = FakeGpuTexture.Create(1280, 720, GpuFormat.Rgba8);
        Action convert = () => converter.Convert(frame);

        convert.Should().Throw<IOException>().WithMessage("GPU video conversion failed: its completion query returned 0x887A0005.");
        _device.Created.Single().IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AProcessorFailureReleasesTheTexture()
    {
        using WindowsVideoConverter converter = WindowsVideoConverter.Create(_device, 1280, 720, _clock);
        Processor.ConvertFailure = new InvalidOperationException("blt failed");

        using var frame = FakeGpuTexture.Create(1280, 720, GpuFormat.Rgba8);
        Action convert = () => converter.Convert(frame);

        convert.Should().Throw<InvalidOperationException>().WithMessage("blt failed");
        _device.Created.Single().IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void DisposeReleasesTheProcessorButNotTheBorrowedDevice()
    {
        WindowsVideoConverter.Create(_device, 1280, 720, _clock).Dispose();

        Processor.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse();
    }
}
