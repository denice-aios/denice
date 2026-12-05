// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS card-fact reads on the real Mac of each macOS leg (osx-arm64 and osx-x64): every sysctl read gives a value
/// or a named Unknown and never throws; the machine's own architecture is arm64 or x64; an Arm Mac counts its performance
/// and efficiency cores (they add up to its physical cores); an Intel Mac, which has no <c>hw.optional.arm64</c>, takes the formula's
/// "otherwise" row (x64) and has one kind of core. Each test reads them on its own layer over production.
/// </summary>
public sealed class MacSystemFactsTests
{
    [Fact]
    public void TheOperatingSystemReads_AreTheMacs()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        OperatingSystemReading reading = ServiceLookup.Get<IPlatformSystem>().ReadOperatingSystem();

        reading.Type.Should().Be(OperatingSystemType.MacOS);
        reading.Name.Value.Should().Be("macOS");
        reading.Version.Value.Should().MatchRegex(@"^\d+\.\d+(\.\d+)?$");
        reading.Build.State.Should().Be(MachineFactState.Known, reading.Build.Reason);
        reading.Kernel.Value.Should().MatchRegex(@"^\d+\.\d+\.\d+$");
        reading.ProductType.State.Should().Be(MachineFactState.NotApplicable);
        reading.UpdateRevision.State.Should().Be(MachineFactState.NotApplicable);
    }

    [Fact]
    public void TheMacsRelease_IsInTheReleaseNameTable()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<IMachineFacts>().OperatingSystem.ReleaseName.State.Should().Be(MachineFactState.Known, ServiceLookup.Get<IMachineFacts>().OperatingSystem.ReleaseName.Reason);
    }

    [Fact]
    public void TheProcessorReads_GiveAValueOrANamedUnknown()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ProcessorReading reading = ServiceLookup.Get<IPlatformSystem>().ReadProcessor();

        reading.Brand.State.Should().Be(MachineFactState.Known, reading.Brand.Reason);
        reading.PhysicalCores.Value.Should().BePositive();
        reading.LogicalThreads.Value.Should().BeGreaterThanOrEqualTo(reading.PhysicalCores.Value);
        reading.Vendor.State.Should().NotBe(MachineFactState.NotApplicable);
        if (reading.Vendor.State == MachineFactState.Unknown)
        {
            reading.Vendor.Reason.Should().Be("macOS gives no value for sysctl machdep.cpu.vendor.");
        }
    }

    [Fact]
    public void TheMachineArchitecture_IsArm64OrX64_AndAnArm64ProcessRunsOnArm64()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        Architecture machine = ServiceLookup.Get<IMachineFacts>().Processor.MachineArchitecture.Value;

        machine.Should().BeOneOf(Architecture.Arm64, Architecture.X64);
        if (ServiceLookup.Get<IMachineFacts>().Processor.DeniceArchitecture.Value == Architecture.Arm64)
        {
            machine.Should().Be(Architecture.Arm64);
        }
    }

    [Fact]
    public void AnArmMac_CountsItsKindsOfCore_AndAnIntelMac_HasOneKind()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ProcessorFacts processor = ServiceLookup.Get<IMachineFacts>().Processor;

        if (processor.MachineArchitecture.Value == Architecture.Arm64)
        {
            processor.PerformanceCores.State.Should().NotBe(MachineFactState.Unknown, processor.PerformanceCores.Reason);
            processor.PerformanceCores.State.Should().Be(processor.EfficiencyCores.State);
            int kinds = processor.PerformanceCores.Value + processor.EfficiencyCores.Value;
            (processor.PerformanceCores.State == MachineFactState.NotApplicable || kinds == processor.PhysicalCores.Value)
                .Should().BeTrue("an Arm Mac's performance and efficiency cores are all its physical cores");
        }
        else
        {
            processor.Manufacturer.Value.Should().Be("Intel");
            processor.PerformanceCores.State.Should().Be(MachineFactState.NotApplicable);
            processor.EfficiencyCores.State.Should().Be(MachineFactState.NotApplicable);
        }
    }
}
