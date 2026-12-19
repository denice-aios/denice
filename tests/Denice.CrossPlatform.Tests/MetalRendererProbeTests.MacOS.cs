// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The real machine model and Metal renderer probe on a Mac whose graphics Chromium runs on: the platform reports the
/// model, the probe finds a Mac2-family Metal device, and the browser graphics check passes.
/// </summary>
public sealed class MetalRendererProbeTests(ITestOutputHelper output)
{
    // GPU: the real Metal device. Only the osx-arm64 leg runs it until Intel Mac GPU hardware exists.
    [Fact]
    [Trait("Category", "GpuHardware")]
    public void TheModelAndAMac2FamilyMetalDeviceAreReadAndTheCheckPasses()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IPlatformSystem system = ServiceLookup.Get<IPlatformSystem>();
        IMetalRendererProbe probe = ServiceLookup.Get<IMetalRendererProbe>();

        string? model = system.GetMachineModel();
        MetalRendererFacts facts = probe.Read();
        output.WriteLine($"Machine model {model}; GPU {facts.GpuName}; Metal device {facts.HasMetalDevice}; Mac2 family {facts.SupportsMac2Family}.");

        model.Should().NotBeNullOrWhiteSpace().And.MatchRegex(@"^[A-Za-z]+\d+,\d+$");
        facts.HasMetalDevice.Should().BeTrue();
        facts.GpuName.Should().NotBeNullOrWhiteSpace();
        facts.SupportsMac2Family.Should().BeTrue();
        Action check = ServiceLookup.Get<IBrowserGraphicsCheck>().EnsureSupported;
        check.Should().NotThrow();
    }

    // Not hardware: the machine model is a system call every Mac leg answers.
    [Fact]
    public void ThePlatformReportsTheMachineModel()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IPlatformSystem>().GetMachineModel().Should().NotBeNullOrWhiteSpace().And.MatchRegex(@"^[A-Za-z]+\d+,\d+$");
    }
}
