// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Hardware.Desktop;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The check that refuses to start the browser on a Mac whose graphics Chromium's Metal renderer (ANGLE) refuses, against
/// system information and a Metal probe with no hardware: each of ANGLE's refusal reasons, in ANGLE's order, and the Macs
/// that pass. Not hardware tests: they run on every Mac leg.
/// </summary>
public sealed class BrowserGraphicsCheckTests
{
    private readonly FakeMetalRendererProbe _probe = new();
    private string? _model = "Macmini9,1";

    [Theory]
    [InlineData("Macmini9,1", "Apple M1")]
    [InlineData("Macmini8,1", "Intel UHD Graphics 630")]
    [InlineData("MacBookPro13,1", "Intel Iris Graphics 550")]
    [InlineData("MacBookAir8,1", "Intel UHD Graphics 617")]
    [InlineData("MacBook9,1", "Intel HD Graphics 515")]
    [InlineData("iMac17,1", "AMD Radeon R9 M380")]
    [InlineData("iMacPro1,1", "AMD Radeon Pro Vega 56")]
    [InlineData("Mac14,2", "Apple M2")]
    [InlineData("MacPro6,1", "AMD FirePro D500")]
    [InlineData("VirtualMac2,1", "Apple Paravirtualized Graphics Device")]
    [InlineData("Macmini", "a model ANGLE cannot parse")]
    public void AMacWhoseModelAndMac2FamilyMetalGpuAngleAcceptsPasses(string model, string gpu)
    {
        _model = model;
        _probe.Facts = new MetalRendererFacts(gpu, true, true);

        Action check = Check().EnsureSupported;

        check.Should().NotThrow();
        _probe.Reads.Should().Be(1);
    }

    [Theory]
    [InlineData("Macmini6,2", "Macmini", "Macmini8,1")]
    [InlineData("Macmini7,1", "Macmini", "Macmini8,1")]
    [InlineData("MacBookPro12,1", "MacBookPro", "MacBookPro13,1")]
    [InlineData("MacBookAir7,2", "MacBookAir", "MacBookAir8,1")]
    [InlineData("MacBook8,1", "MacBook", "MacBook9,1")]
    [InlineData("iMac16,2", "iMac", "iMac17,1")]
    [InlineData("iMacPro1,0", "iMacPro", "iMacPro1,1")]
    public void AModelBelowAnglesMinimumIsRefusedEvenWithAMac2FamilyGpu(string model, string family, string minimum)
    {
        _model = model;
        _probe.Facts = new MetalRendererFacts("Apple Paravirtualized Graphics Device", true, true);

        Action check = Check().EnsureSupported;

        check.Should().Throw<PlatformNotSupportedException>().WithMessage(
            $"This Mac's graphics ({model}, Apple Paravirtualized Graphics Device) cannot run Denice's browser: Chromium's Metal renderer does not run on {family} models older than {minimum}.");
    }

    [Fact]
    public void TheModelIsCheckedBeforeTheMetalDevice()
    {
        _model = "Macmini6,2";
        _probe.Facts = new MetalRendererFacts(null, false, false);

        Action check = Check().EnsureSupported;

        check.Should().Throw<PlatformNotSupportedException>().WithMessage("This Mac's graphics (Macmini6,2, no Metal GPU) cannot run Denice's browser: Chromium's Metal renderer does not run on Macmini models older than Macmini8,1.");
    }

    [Fact]
    public void AMacWithNoMetalDeviceIsRefused()
    {
        _model = "Macmini8,1";
        _probe.Facts = new MetalRendererFacts(null, false, false);

        Action check = Check().EnsureSupported;

        check.Should().Throw<PlatformNotSupportedException>().WithMessage("This Mac's graphics (Macmini8,1, no Metal GPU) cannot run Denice's browser: Chromium requires Metal on a Mac2-family GPU, and this Mac has no Metal GPU.");
    }

    [Fact]
    public void AMetalGpuOutsideTheMac2FamilyIsRefused()
    {
        _model = "MacPro6,1";
        _probe.Facts = new MetalRendererFacts("AMD FirePro D300", true, false);

        Action check = Check().EnsureSupported;

        check.Should().Throw<PlatformNotSupportedException>().WithMessage("This Mac's graphics (MacPro6,1, AMD FirePro D300) cannot run Denice's browser: Chromium requires Metal on a Mac2-family GPU, and this GPU is not in the Mac2 family.");
    }

    [Fact]
    public void AModelTheOsDoesNotReportIsNotAReasonToRefuseButTheGpuStillIsChecked()
    {
        _model = null;
        _probe.Facts = new MetalRendererFacts("Unknown GPU", true, false);

        Action check = Check().EnsureSupported;

        check.Should().Throw<PlatformNotSupportedException>().WithMessage("This Mac's graphics (unknown model, Unknown GPU) cannot run Denice's browser: Chromium requires Metal on a Mac2-family GPU*");
    }

    // The machine model arrives through the platform's system information, built over the fake by SystemServicesBuilder.
    private BrowserGraphicsCheck Check()
    {
        SystemServicesBuilder builder = SystemServicesBuilder.Fake();
        builder.OnPlatform().With(FakePlatformSystem.Create(_model));
        return new BrowserGraphicsCheck(builder.Build().Platform.System, _probe);
    }
}
