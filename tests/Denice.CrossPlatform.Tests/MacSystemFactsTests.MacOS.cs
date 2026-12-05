// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS card-fact reads on the real Mac of each macOS leg (osx-arm64 and osx-x64): every sysctl read gives a value
/// or a named Unknown and never throws; the machine's own architecture is arm64 or x64; an Arm Mac counts its performance
/// and efficiency cores (they add up to its physical cores); an Intel Mac, which has no <c>hw.optional.arm64</c>, takes the formula's
/// "otherwise" row (x64) and has one kind of core.
/// </summary>
public sealed class MacSystemFactsTests
{
    private readonly ISystemServices _services = SystemServicesBuilder.Real().Build();

    private IPlatformSystem System => _services.Platform.System;

    private IMachineFacts Facts => _services.MachineFacts;

    [Fact]
    public void TheOperatingSystemReads_AreTheMacs()
    {
        OperatingSystemReading reading = System.ReadOperatingSystem();

        reading.Type.Should().Be(OperatingSystemType.MacOS);
        reading.Name.Value.Should().Be("macOS");
        reading.Version.Value.Should().MatchRegex(@"^\d+\.\d+(\.\d+)?$");
        reading.Build.State.Should().Be(MachineFactState.Known, reading.Build.Reason);
        reading.Kernel.Value.Should().MatchRegex(@"^\d+\.\d+\.\d+$");
        reading.ProductType.State.Should().Be(MachineFactState.NotApplicable);
        reading.UpdateRevision.State.Should().Be(MachineFactState.NotApplicable);
    }

    [Fact]
    public void TheMacsRelease_IsInTheReleaseNameTable() =>
        Facts.OperatingSystem.ReleaseName.State.Should().Be(MachineFactState.Known, Facts.OperatingSystem.ReleaseName.Reason);

    [Fact]
    public void TheProcessorReads_GiveAValueOrANamedUnknown()
    {
        ProcessorReading reading = System.ReadProcessor();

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
        Architecture machine = Facts.Processor.MachineArchitecture.Value;

        machine.Should().BeOneOf(Architecture.Arm64, Architecture.X64);
        if (Facts.Processor.DeniceArchitecture.Value == Architecture.Arm64)
        {
            machine.Should().Be(Architecture.Arm64);
        }
    }

    [Fact]
    public void AnArmMac_CountsItsKindsOfCore_AndAnIntelMac_HasOneKind()
    {
        ProcessorFacts processor = Facts.Processor;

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
