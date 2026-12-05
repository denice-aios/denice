// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Engine.Machine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The one <see cref="IMachineFacts"/>: each group is read once, the first time it is asked for, through the platform's
/// system readings and the formula table; a missing machine model is Unknown with its reason; and the real container
/// answers on every system without throwing.
/// </summary>
public sealed class MachineFactsTests
{
    [Fact]
    public void NothingIsReadUntilAFactIsAskedFor_ThenEachGroupIsReadOnce()
    {
        int operatingSystemReads = 0;
        int processorReads = 0;
        IPlatformSystem system = FakePlatformSystem.Create(
            "MacBookPro16,1",
            FakePlatformSystem.UnknownOperatingSystem(OperatingSystemType.MacOS),
            FakePlatformSystem.UnknownProcessor());
        IMachineFacts facts = MachineFacts.Create(
            () =>
            {
                operatingSystemReads++;
                return system.ReadOperatingSystem();
            },
            () =>
            {
                processorReads++;
                return system.ReadProcessor();
            },
            system.GetMachineModel,
            () => Architecture.X64);

        operatingSystemReads.Should().Be(0);
        processorReads.Should().Be(0);

        _ = facts.OperatingSystem;
        _ = facts.Processor;
        _ = facts.OperatingSystem;
        _ = facts.Processor;

        operatingSystemReads.Should().Be(1);
        processorReads.Should().Be(1);
    }

    [Fact]
    public void TheFactsComeThroughTheFormulas()
    {
        IMachineFacts facts = Create(
            "MacBookPro16,1",
            FakePlatformSystem.UnknownOperatingSystem(OperatingSystemType.MacOS) with { Version = new MachineFact<string>("26.6.2") },
            FakePlatformSystem.UnknownProcessor() with { Brand = new MachineFact<string>("Apple M2 Pro") },
            Architecture.Arm64);

        facts.OperatingSystem.Type.Value.Should().Be(OperatingSystemType.MacOS);
        facts.OperatingSystem.ReleaseName.Value.Should().Be("Tahoe");
        facts.Processor.MachineArchitecture.Value.Should().Be(Architecture.X64);
        facts.Processor.DeniceArchitecture.Value.Should().Be(Architecture.Arm64);
        facts.Processor.Manufacturer.Value.Should().Be("Apple");
        facts.Processor.Chip.Value.Should().Be("M2 Pro");
        facts.Processor.PhysicalCores.Reason.Should().Be(FakePlatformSystem.NotSupplied);
        facts.ModelId.Value.Should().Be("MacBookPro16,1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoMachineModel_IsUnknownWithTheReason(string? model)
    {
        MachineFact<string> modelId = Create(
            model,
            FakePlatformSystem.UnknownOperatingSystem(OperatingSystemType.Linux),
            FakePlatformSystem.UnknownProcessor(),
            Architecture.X64).ModelId;

        modelId.State.Should().Be(MachineFactState.Unknown);
        modelId.Reason.Should().Be("The system reports no machine model.");
    }

    [Fact]
    public void TheRealContainer_AnswersTheOperatingSystemAndProcessorWithoutThrowing()
    {
        IMachineFacts facts = SystemServicesBuilder.Real().Build().MachineFacts;

        facts.OperatingSystem.Type.State.Should().Be(MachineFactState.Known);
        facts.OperatingSystem.Brand.State.Should().Be(MachineFactState.Known, facts.OperatingSystem.Brand.Reason);
        facts.Processor.DeniceArchitecture.State.Should().Be(MachineFactState.Known);
        facts.Processor.LogicalThreads.State.Should().Be(MachineFactState.Known, facts.Processor.LogicalThreads.Reason);
    }

    [Theory]
    [InlineData(MachineFactState.Known, "a reason")]
    [InlineData(MachineFactState.Unknown, null)]
    [InlineData(MachineFactState.Unknown, " ")]
    [InlineData(MachineFactState.NotApplicable, "a reason")]
    public void AFactWithNoValue_IsUnknownWithAReasonOrDoesNotApplyWithNone(MachineFactState state, string? reason)
    {
        Action create = () => _ = new MachineFact<int>(state, reason);

        create.Should().Throw<ArgumentException>();
    }

    private static IMachineFacts Create(
        string? model,
        OperatingSystemReading operatingSystem,
        ProcessorReading processor,
        Architecture deniceArchitecture) =>
        MachineFacts.Create(() => operatingSystem, () => processor, () => model, () => deniceArchitecture);
}
