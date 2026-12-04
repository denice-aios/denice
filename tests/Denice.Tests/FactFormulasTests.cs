// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Engine.Machine;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The one formula table (machine-facts.html, "Derived facts, by formula"): one theory row per formula row, the three
/// real readings the page shows (Tim's Mac, the Windows GPU runner, the Linux GPU runner) giving its result column, and
/// an input no row names giving Unknown with its reason, never a guess.
/// </summary>
public sealed class FactFormulasTests
{
    private const string NoRecord = "not in the runner’s record";

    [Theory]
    [InlineData("27.0", "Golden Gate")]
    [InlineData("26.6.2", "Tahoe")]
    [InlineData("15.1", "Sequoia")]
    [InlineData("14.7.1", "Sonoma")]
    [InlineData("13.0", "Ventura")]
    [InlineData("12.7.6", "Monterey")]
    [InlineData("11.7.10", "Big Sur")]
    public void Release_EachMacMajorVersion_IsItsReleaseName(string version, string release) =>
        Known(FactFormulas.ReleaseName(Mac(version))).Should().Be(release);

    [Theory]
    [InlineData("10.15.7", "macOS 10 is not in Denice's release-name table.")]
    [InlineData("28.0", "macOS 28 is not in Denice's release-name table.")]
    [InlineData("beta", "macOS version beta has no major version number.")]
    public void Release_AMacVersionNoRowNames_IsUnknownWithTheReason(string version, string reason) =>
        Reason(FactFormulas.ReleaseName(Mac(version))).Should().Be(reason);

    [Theory]
    [InlineData(OperatingSystemType.Windows)]
    [InlineData(OperatingSystemType.Linux)]
    public void Release_OffMacOS_IsTheSystemsOwnReleaseName(OperatingSystemType type) =>
        Known(FactFormulas.ReleaseName(Os(type) with { ReleaseName = Fact("noble") })).Should().Be("noble");

    [Theory]
    [InlineData("WinNT", "22000", "Windows 11")]
    [InlineData("WinNT", "26100", "Windows 11")]
    [InlineData("WinNT", "21999", "Windows 10")]
    [InlineData("WinNT", "19045", "Windows 10")]
    [InlineData("ServerNT", "14393", "Windows Server 2016")]
    [InlineData("ServerNT", "17763", "Windows Server 2019")]
    [InlineData("ServerNT", "20348", "Windows Server 2022")]
    [InlineData("LanmanNT", "26100", "Windows Server 2025")]
    public void Brand_EachWindowsProductTypeAndBuild_IsItsBrand(string productType, string build, string brand) =>
        Known(FactFormulas.Brand(Windows(productType, build))).Should().Be(brand);

    [Fact]
    public void Brand_AWindowsServerBuildNoRowNames_IsUnknownWithTheReason() =>
        Reason(FactFormulas.Brand(Windows("ServerNT", "25398"))).Should().Be("Windows Server build 25398 is not in Denice's brand table.");

    [Fact]
    public void Brand_AnUnknownProductType_PassesItsReasonOn() =>
        Reason(FactFormulas.Brand(Windows(null, "20348"))).Should().Be(NoRecord);

    [Theory]
    [InlineData(OperatingSystemType.MacOS, "macOS")]
    [InlineData(OperatingSystemType.Linux, "Ubuntu")]
    public void Brand_OffWindows_IsTheSystemsOwnName(OperatingSystemType type, string name) =>
        Known(FactFormulas.Brand(Os(type) with { Name = Fact(name) })).Should().Be(name);

    [Fact]
    public void WindowsVersion_IsTenZeroBuildAndUpdateRevision() =>
        Known(FactFormulas.Version(Windows("WinNT", "26100") with { UpdateRevision = new MachineFact<int>(4652) }))
            .Should().Be("10.0.26100.4652");

    [Fact]
    public void WindowsVersion_WithNoUpdateRevision_IsTenZeroBuild() =>
        Known(FactFormulas.Version(Windows("WinNT", "26100"))).Should().Be("10.0.26100");

    [Fact]
    public void WindowsUpdateRevision_ThatCouldNotBeRead_KeepsItsReason_AndTheVersionIsTenZeroBuild()
    {
        const string Unread = @"The registry has no SOFTWARE\Microsoft\Windows NT\CurrentVersion\UBR value.";

        OperatingSystemFacts facts = FactFormulas.OperatingSystem(Windows("WinNT", "26100") with { UpdateRevision = Unknown<int>(Unread) });

        Reason(facts.UpdateRevision).Should().Be(Unread);
        Known(facts.Version).Should().Be("10.0.26100");
    }

    [Fact]
    public void WindowsUpdateRevision_ThatWasRead_IsPassedOn() =>
        Known(FactFormulas.OperatingSystem(Windows("WinNT", "26100") with { UpdateRevision = new MachineFact<int>(4652) }).UpdateRevision)
            .Should().Be(4652);

    [Theory]
    [InlineData(OperatingSystemType.MacOS)]
    [InlineData(OperatingSystemType.Linux)]
    public void UpdateRevision_OffWindows_DoesNotApply(OperatingSystemType type) =>
        FactFormulas.OperatingSystem(Os(type) with { UpdateRevision = new MachineFact<int>(MachineFactState.NotApplicable, null) })
            .UpdateRevision.State.Should().Be(MachineFactState.NotApplicable);

    [Fact]
    public void WindowsVersion_WithNoBuild_IsUnknownWithTheBuildsReason() =>
        Reason(FactFormulas.Version(Windows("WinNT", null))).Should().Be(NoRecord);

    [Theory]
    [InlineData(OperatingSystemType.MacOS, "1", Architecture.Arm64)]
    [InlineData(OperatingSystemType.MacOS, "0", Architecture.X64)]
    [InlineData(OperatingSystemType.Windows, "0x8664", Architecture.X64)]
    [InlineData(OperatingSystemType.Windows, "0xAA64", Architecture.Arm64)]
    [InlineData(OperatingSystemType.Linux, "x86_64", Architecture.X64)]
    [InlineData(OperatingSystemType.Linux, "aarch64", Architecture.Arm64)]
    public void Arch_EachSystemsMachineReading_IsItsArchitecture(OperatingSystemType type, string raw, Architecture architecture) =>
        Known(FactFormulas.MachineArchitecture(type, Fact(raw))).Should().Be(architecture);

    [Fact]
    public void Arch_AMacWithNoArm64Key_TakesTheOtherwiseRow() =>
        Known(FactFormulas.MachineArchitecture(OperatingSystemType.MacOS, Unknown<string>("macOS gives no value for sysctl hw.optional.arm64.")))
            .Should().Be(Architecture.X64);

    [Theory]
    [InlineData(OperatingSystemType.Windows, "0x014C")]
    [InlineData(OperatingSystemType.Linux, "riscv64")]
    public void Arch_AMachineNoRowNames_IsUnknownWithTheReason(OperatingSystemType type, string raw) =>
        Reason(FactFormulas.MachineArchitecture(type, Fact(raw))).Should().Be($"The machine type {raw} is not in Denice's architecture table.");

    [Theory]
    [InlineData("GenuineIntel", "Intel")]
    [InlineData("AuthenticAMD", "AMD")]
    [InlineData("0x41", "Arm")]
    [InlineData("0x51", "Qualcomm")]
    [InlineData("0x61", "Apple")]
    [InlineData("0xC0", "Ampere")]
    [InlineData("0xc0", "Ampere")]
    [InlineData("Apple M2 Pro", "Apple")]
    [InlineData("Qualcomm Technologies Inc", FactFormulas.OtherMaker)]
    [InlineData("HygonGenuine", FactFormulas.OtherMaker)]
    public void Maker_EachRawMaker_IsItsCleanedMaker(string raw, string maker) =>
        Known(FactFormulas.Manufacturer(Fact(raw))).Should().Be(maker);

    [Fact]
    public void Maker_AnAppleChip_HasNoVendorSoItsBrandTextIsTheRawMaker()
    {
        ProcessorReading appleChip = Cpu() with { Vendor = Unknown<string>("macOS gives no value for sysctl machdep.cpu.vendor."), Brand = Fact("Apple M2 Pro") };

        Known(FactFormulas.ManufacturerRaw(appleChip)).Should().Be("Apple M2 Pro");
    }

    [Fact]
    public void Maker_NoVendorAndNoAppleBrand_IsUnknownWithTheVendorsReason() =>
        Reason(FactFormulas.ManufacturerRaw(Cpu() with { Brand = Fact("Some Chip") })).Should().Be(NoRecord);

    [Theory]
    [InlineData("Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz", "Core i9-9980HK")]
    [InlineData("AMD EPYC 7V12 64-Core Processor", "EPYC 7V12")]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", "Ryzen 9 7950X")]
    [InlineData("AMD Ryzen 7 PRO 7840U w/ Radeon 780M Graphics", "Ryzen 7 PRO 7840U")]
    [InlineData("Intel(R) Xeon(R) Platinum 8370C CPU @ 2.80GHz", "Xeon Platinum 8370C")]
    [InlineData("13th Gen Intel(R) Core(TM) i7-13700H", "Core i7-13700H")]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H", "Core Ultra 7 155H")]
    [InlineData("Apple M2 Pro", "M2 Pro")]
    [InlineData("Snapdragon(R) X Elite - X1E78100 - Qualcomm(R) Oryon(TM) CPU", "Snapdragon X Elite")]
    [InlineData("AMD Ryzen 9 7945HX with Radeon Graphics", "Ryzen 9 7945HX")]
    [InlineData("AMD Ryzen Threadripper PRO 3995WX 64-Cores", "Ryzen Threadripper PRO 3995WX")]
    [InlineData("AMD Ryzen 7 5800XT 8-Core Processor", "Ryzen 7 5800XT")]
    [InlineData("Intel(R) Xeon(R) CPU E5-2673 v4 @ 2.30GHz", "Xeon E5-2673 v4")]
    [InlineData("12th Gen Intel(R) Core(TM) i7-1265U", "Core i7-1265U")]
    public void Chip_IsTheBrandStringWithoutTheMakerAndTheWordsAfterTheModel(string brand, string chip) =>
        Known(FactFormulas.Chip(Fact(brand))).Should().Be(chip);

    [Fact]
    public void Chip_ABrandStringWithNoModel_IsUnknownWithTheReason() =>
        Reason(FactFormulas.Chip(Fact("Intel(R) CPU"))).Should().Be("The brand string \"Intel(R) CPU\" names no model.");

    [Fact]
    public void Perf_TwoKindsOfCore_CountsTheHigherKindAsPerformance()
    {
        MachineFact<ImmutableArray<int>> classes = new([4, 8]);

        Known(FactFormulas.PerformanceCores(classes)).Should().Be(8);
        Known(FactFormulas.EfficiencyCores(classes)).Should().Be(4);
    }

    [Fact]
    public void Perf_ThreeKindsOfCore_CountsEveryKindBelowTheHighestAsEfficiency()
    {
        MachineFact<ImmutableArray<int>> classes = new([4, 3, 1]);

        Known(FactFormulas.PerformanceCores(classes)).Should().Be(1);
        Known(FactFormulas.EfficiencyCores(classes)).Should().Be(7);
    }

    [Fact]
    public void Perf_OneKindOfCore_DoesNotApply()
    {
        MachineFact<ImmutableArray<int>> classes = new([8]);

        FactFormulas.PerformanceCores(classes).State.Should().Be(MachineFactState.NotApplicable);
        FactFormulas.EfficiencyCores(classes).State.Should().Be(MachineFactState.NotApplicable);
    }

    [Fact]
    public void TimsMac_GivesThePagesResults()
    {
        OperatingSystemReading os = Mac("26.6.2") with
        {
            Name = Fact("macOS"),
            Build = Fact("25G83"),
            Kernel = Fact("25.6.0"),
        };
        ProcessorReading cpu = Cpu() with
        {
            Architecture = Unknown<string>("macOS gives no value for sysctl hw.optional.arm64."),
            Vendor = Fact("GenuineIntel"),
            Brand = Fact("Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz"),
            PhysicalCores = new MachineFact<int>(8),
            LogicalThreads = new MachineFact<int>(16),
            CoresByClass = new MachineFact<ImmutableArray<int>>([8]),
        };

        OperatingSystemFacts osFacts = FactFormulas.OperatingSystem(os);
        ProcessorFacts cpuFacts = FactFormulas.Processor(OperatingSystemType.MacOS, cpu, Architecture.X64);

        Known(osFacts.Brand).Should().Be("macOS");
        Known(osFacts.ReleaseName).Should().Be("Tahoe");
        Known(osFacts.Version).Should().Be("26.6.2");
        Known(osFacts.Build).Should().Be("25G83");
        Known(osFacts.Kernel).Should().Be("25.6.0");
        Known(cpuFacts.MachineArchitecture).Should().Be(Architecture.X64);
        Known(cpuFacts.Manufacturer).Should().Be("Intel");
        Known(cpuFacts.Chip).Should().Be("Core i9-9980HK");
        Known(cpuFacts.PhysicalCores).Should().Be(8);
        Known(cpuFacts.LogicalThreads).Should().Be(16);
        cpuFacts.PerformanceCores.State.Should().Be(MachineFactState.NotApplicable);
    }

    [Fact]
    public void TheWindowsRunnersOperatingSystem_GivesThePagesResults()
    {
        OperatingSystemFacts osFacts = FactFormulas.OperatingSystem(Windows("ServerNT", "20348"));

        Known(osFacts.Brand).Should().Be("Windows Server 2022");
        Known(osFacts.Version).Should().Be("10.0.20348");
        Reason(osFacts.UpdateRevision).Should().Be(NoRecord);
    }

    [Fact]
    public void TheLinuxRunnersOperatingSystem_GivesThePagesResults()
    {
        OperatingSystemReading os = Os(OperatingSystemType.Linux) with
        {
            Name = Fact("Ubuntu"),
            ReleaseName = Fact("noble"),
            Version = Fact("24.04"),
            Kernel = Fact("6.17.0-1011-azure"),
        };

        OperatingSystemFacts osFacts = FactFormulas.OperatingSystem(os);

        Known(osFacts.Brand).Should().Be("Ubuntu");
        Known(osFacts.ReleaseName).Should().Be("noble");
        Known(osFacts.Version).Should().Be("24.04");
        Known(osFacts.Kernel).Should().Be("6.17.0-1011-azure");
    }

    // Both runners have the same processor; neither record has the kinds of core (the page's result: Unknown).
    [Theory]
    [InlineData(OperatingSystemType.Windows, "0x8664", "EfficiencyClass")]
    [InlineData(OperatingSystemType.Linux, "x86_64", "cpu_capacity")]
    public void EachRunnersProcessor_GivesThePagesResults(OperatingSystemType type, string machine, string kindsOfCore)
    {
        ProcessorReading cpu = Cpu() with
        {
            Architecture = Fact(machine),
            Vendor = Fact("AuthenticAMD"),
            Brand = Fact("AMD EPYC 7V12 64-Core Processor"),
            LogicalThreads = new MachineFact<int>(4),
            CoresByClass = Unknown<ImmutableArray<int>>(kindsOfCore + " is " + NoRecord),
        };

        ProcessorFacts cpuFacts = FactFormulas.Processor(type, cpu, Architecture.X64);

        Known(cpuFacts.MachineArchitecture).Should().Be(Architecture.X64);
        Known(cpuFacts.Manufacturer).Should().Be("AMD");
        Known(cpuFacts.Chip).Should().Be("EPYC 7V12");
        Known(cpuFacts.LogicalThreads).Should().Be(4);
        Reason(cpuFacts.PerformanceCores).Should().Be(kindsOfCore + " is " + NoRecord);
    }

    [Fact]
    public void Processor_DeniceArchitecture_IsTheArchitectureDeniceRunsAs() =>
        Known(FactFormulas.Processor(OperatingSystemType.MacOS, Cpu(), Architecture.Arm64).DeniceArchitecture).Should().Be(Architecture.Arm64);

    private static T Known<T>(MachineFact<T> fact)
        where T : notnull
    {
        fact.State.Should().Be(MachineFactState.Known, fact.Reason);
        return fact.Value!;
    }

    private static string Reason<T>(MachineFact<T> fact)
        where T : notnull
    {
        fact.State.Should().Be(MachineFactState.Unknown);
        return fact.Reason!;
    }

    private static MachineFact<string> Fact(string value) => new(value);

    private static MachineFact<T> Unknown<T>(string reason)
        where T : notnull => new(MachineFactState.Unknown, reason);

    private static MachineFact<string> FactOrUnknown(string? value) => value is null ? Unknown<string>(NoRecord) : Fact(value);

    // Every reading Unknown, not in the runner's record, until a test names it.
    private static OperatingSystemReading Os(OperatingSystemType type) => new(
        type,
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<int>(NoRecord),
        Unknown<string>(NoRecord));

    private static OperatingSystemReading Mac(string version) => Os(OperatingSystemType.MacOS) with { Version = Fact(version) };

    private static OperatingSystemReading Windows(string? productType, string? build) =>
        Os(OperatingSystemType.Windows) with { ProductType = FactOrUnknown(productType), Build = FactOrUnknown(build) };

    private static ProcessorReading Cpu() => new(
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<string>(NoRecord),
        Unknown<int>(NoRecord),
        Unknown<int>(NoRecord),
        Unknown<ImmutableArray<int>>(NoRecord));
}
