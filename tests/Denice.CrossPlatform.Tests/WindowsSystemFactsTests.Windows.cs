// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows;
using Denice.Engine.Diagnostics;
using Denice.Engine.Machine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows card-fact reads: on the real Windows of each Windows leg, the brand follows the table (a Windows brand, never Unknown) and the version is
/// <c>10.0.&lt;build&gt;.&lt;UBR&gt;</c>; a registry value that is absent is Unknown with the reason, not an error; and
/// the processor core records <c>GetLogicalProcessorInformationEx</c> returns are counted by core, thread and kind.
/// </summary>
public sealed class WindowsSystemFactsTests
{
    private const int RecordLength = 48;

    [Fact]
    public void TheBrand_FollowsTheTable_AndTheVersion_IsTenZeroBuildAndUpdateRevision()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        OperatingSystemReading reading = ServiceLookup.Get<IPlatformSystem>().ReadOperatingSystem();
        OperatingSystemFacts facts = ServiceLookup.Get<IMachineFacts>().OperatingSystem;

        reading.Type.Should().Be(OperatingSystemType.Windows);
        facts.Brand.State.Should().Be(MachineFactState.Known, facts.Brand.Reason);
        facts.Brand.Value.Should().StartWith("Windows ");
        facts.Version.Value.Should().Be($"10.0.{reading.Build.Value}.{reading.UpdateRevision.Value}");
        reading.Kernel.Should().Be(reading.Build);
    }

    [Fact]
    public void TheProcessorReads_GiveTheMachineAndItsCores()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        ProcessorFacts facts = ServiceLookup.Get<IMachineFacts>().Processor;

        facts.MachineArchitecture.Value.Should().BeOneOf(Architecture.X64, Architecture.Arm64);
        facts.ChipRaw.State.Should().Be(MachineFactState.Known, facts.ChipRaw.Reason);
        facts.ManufacturerRaw.State.Should().Be(MachineFactState.Known, facts.ManufacturerRaw.Reason);
        facts.PhysicalCores.Value.Should().BePositive();
        facts.LogicalThreads.Value.Should().BeGreaterThanOrEqualTo(facts.PhysicalCores.Value);
    }

    [Fact]
    public void AnAbsentRegistryValue_IsUnknownWithTheReason()
    {
        const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        MachineFact<string> value = WindowsSystem.RegistryText(Key, "DeniceNoSuchValue");

        value.State.Should().Be(MachineFactState.Unknown);
        value.Reason.Should().Be($"The registry has no {Key}\\DeniceNoSuchValue value.");
    }

    [Fact]
    public void AnUnreadableUpdateRevision_ReachesTheOsCardAsUnknownWithTheReason()
    {
        const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        MachineFact<int> unread = WindowsSystem.RegistryNumber(Key, "DeniceNoSuchValue");
        OperatingSystemReading reading = ServiceLookup.Get<IPlatformSystem>().ReadOperatingSystem() with { UpdateRevision = unread };

        OperatingSystemFacts facts = FactFormulas.OperatingSystem(reading);
        OsFacts card = MachineCardFacts.Read(facts, ServiceLookup.Get<IMachineFacts>().Processor).Os;

        unread.State.Should().Be(MachineFactState.Unknown);
        unread.Reason.Should().Be($"The registry has no {Key}\\DeniceNoSuchValue value.");
        facts.UpdateRevision.Should().Be(unread);
        facts.Version.Value.Should().Be($"10.0.{reading.Build.Value}");
        card.UpdateRevision.Should().Be(CardFact.Missing(unread.Reason!));
    }

    [Fact]
    public void CoreRecords_AreCountedByCoreThreadAndKind()
    {
        byte[] records = [.. Core(efficiencyClass: 1, 0b11), .. Core(efficiencyClass: 1, 0b1100), .. Core(efficiencyClass: 0, 0b1_0000)];

        IReadOnlyList<ProcessorCore>? cores = ProcessorCoreRecords.ReadCores(records);

        cores.Should().Equal(new ProcessorCore(1, 2), new ProcessorCore(1, 2), new ProcessorCore(0, 1));
        CoreCounts counts = CoreCounts.FromCores([.. cores!]);
        counts.PhysicalCores.Value.Should().Be(3);
        counts.LogicalThreads.Value.Should().Be(5);
        counts.CoresByClass.Value.Should().Equal(1, 2);
    }

    [Fact]
    public void ACoreInTwoGroups_CountsTheThreadsOfBoth()
    {
        byte[] bytes = new byte[RecordLength + 16];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32), 0b1);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(48), 0b1);

        ProcessorCoreRecords.ReadCores(bytes).Should().Equal(new ProcessorCore(0, 2));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(RecordLength - 1)]
    public void TruncatedRecords_AreNotRead(int length) =>
        ProcessorCoreRecords.ReadCores(Core(efficiencyClass: 0, 0b1).AsSpan(0, length)).Should().BeNull();

    [Fact]
    public void ARecordLongerThanTheBuffer_IsNotRead()
    {
        byte[] bytes = Core(efficiencyClass: 0, 0b1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), RecordLength * 2);

        ProcessorCoreRecords.ReadCores(bytes).Should().BeNull();
    }

    // One RelationProcessorCore record with one group: relationship, size, flags, EfficiencyClass, reserved, group count,
    // then the group's 8-byte mask, its group number and reserved words.
    private static byte[] Core(byte efficiencyClass, ulong mask)
    {
        byte[] bytes = new byte[RecordLength];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, ProcessorCoreRecords.RelationProcessorCore);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), RecordLength);
        bytes[9] = efficiencyClass;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32), mask);
        return bytes;
    }
}
