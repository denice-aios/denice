// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine.Machine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The one <see cref="IMachineFacts"/>: each group is read once, the first time it is asked for, through the platform's
/// system readings and the formula table; a missing machine model is Unknown with its reason; and the real facts
/// production registers answer on every system without throwing.
/// </summary>
public sealed class MachineFactsTests
{
    [Fact]
    public void NothingIsReadUntilAFactIsAskedFor_ThenEachGroupIsReadOnce()
    {
        var reads = new Reads();
        using TestLayer t = Fresh(
            new CountingSystem(
                FakePlatformSystem.Create(
                    "MacBookPro16,1",
                    FakePlatformSystem.UnknownOperatingSystem(OperatingSystemType.MacOS),
                    FakePlatformSystem.UnknownProcessor()),
                reads),
            Architecture.X64);
        IMachineFacts facts = ServiceLookup.Get<IMachineFacts>();

        reads.OperatingSystem.Should().Be(0);
        reads.Processor.Should().Be(0);

        _ = facts.OperatingSystem;
        _ = facts.Processor;
        _ = facts.OperatingSystem;
        _ = facts.Processor;

        reads.OperatingSystem.Should().Be(1);
        reads.Processor.Should().Be(1);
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
    public void TheRealFacts_AnswerTheOperatingSystemAndProcessorWithoutThrowing()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IMachineFacts facts = ServiceLookup.Get<IMachineFacts>();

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

    // Machine facts made fresh over the given readings and the architecture Denice runs as, each read on a test layer
    // that holds them (and gone with it), so every group is read while the layer is current.
    private static IMachineFacts Create(
        string? model,
        OperatingSystemReading operatingSystem,
        ProcessorReading processor,
        Architecture deniceArchitecture)
    {
        using TestLayer t = Fresh(FakePlatformSystem.Create(model, operatingSystem, processor), deniceArchitecture);
        IMachineFacts facts = ServiceLookup.Get<IMachineFacts>();
        _ = facts.OperatingSystem;
        _ = facts.Processor;
        _ = facts.ModelId;
        return facts;
    }

    // A layer with fresh machine facts of its own (production's are shared, read once for the process), over the given
    // platform system and an environment whose process runs as the given architecture; nothing else.
    private static TestLayer Fresh(IPlatformSystem system, Architecture deniceArchitecture)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Fail);
        string home = ServiceLookup.Process.Production<IEnvironment>().GetHomeDirectory();
        return t.Use(system)
            .Use(FakeEnvironment.Create(home, processArchitecture: deniceArchitecture, osArchitecture: deniceArchitecture))
            .Shared<IMachineFacts>(_ => new MachineFacts());
    }

    /// <summary>How often each group of readings was read.</summary>
    private sealed class Reads
    {
        private int operatingSystem;
        private int processor;

        public int OperatingSystem => Volatile.Read(ref operatingSystem);

        public int Processor => Volatile.Read(ref processor);

        public void ReadOperatingSystem() => Interlocked.Increment(ref operatingSystem);

        public void ReadProcessor() => Interlocked.Increment(ref processor);
    }

    /// <summary>A platform system that counts each group of readings it reads.</summary>
    private sealed class CountingSystem(IPlatformSystem system, Reads reads) : IPlatformSystem
    {
        public string? GetMachineModel() => system.GetMachineModel();

        public OperatingSystemReading ReadOperatingSystem()
        {
            reads.ReadOperatingSystem();
            return system.ReadOperatingSystem();
        }

        public ProcessorReading ReadProcessor()
        {
            reads.ReadProcessor();
            return system.ReadProcessor();
        }
    }
}
