// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The recording size every desktop creates its encoder with: the presented pixels, aligned up to even.</summary>
public sealed class EncoderSizeTests
{
    [Theory]
    [InlineData(1024, 1024)]
    [InlineData(1023, 1024)]
    [InlineData(1, 2)]
    [InlineData(0, 2)]
    [InlineData(-5, 2)]
    public void APixelDimension_IsAlignedUpToEven(int pixels, int expected) => Assert.Equal(expected, EncoderSize.Even(pixels));

    [Fact]
    public void APresentedSize_KeepsEvenDimensionsAndRoundsOddOnesUp()
    {
        Assert.Equal(new SKSizeI(1024, 768), EncoderSize.Even(new SKSizeI(1024, 768)));
        Assert.Equal(new SKSizeI(1282, 722), EncoderSize.Even(new SKSizeI(1281, 721)));
    }
}
