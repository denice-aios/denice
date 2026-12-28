// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Posix;
using Denice.Engine.Machine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux card-fact reads over a fake file system on the test layer, from fixtures in the form of the
/// Linux GPU runner's files: os-release, the kernel's release and arch, <c>/proc/cpuinfo</c> and the sysfs topology. The
/// runner's files give Ubuntu / 24.04 / noble / AMD EPYC 7V12 / 4 cores / 4 threads; each ARM implementer code names its
/// maker; an Intel hybrid or an ARM big.LITTLE processor counts its kinds of core; a missing file is Unknown with its
/// reason.
/// </summary>
public sealed class LinuxSystemFactsTests
{
    private const string RunnerOsRelease = """
        PRETTY_NAME="Ubuntu 24.04.5 LTS"
        NAME="Ubuntu"
        VERSION_ID="24.04"
        VERSION="24.04.5 LTS (Noble Numbat)"
        VERSION_CODENAME=noble
        ID=ubuntu
        ID_LIKE=debian
        HOME_URL="https://www.ubuntu.com/"
        SUPPORT_URL="https://help.ubuntu.com/"
        BUG_REPORT_URL="https://bugs.launchpad.net/ubuntu/"
        PRIVACY_POLICY_URL="https://www.ubuntu.com/legal/terms-and-policies/privacy-policy"
        UBUNTU_CODENAME=noble
        LOGO=ubuntu-logo
        """;

    private const string Tab = "\t";

    private const string RunnerCpuInfo = $"""
        processor{Tab}: 0
        vendor_id{Tab}: AuthenticAMD
        cpu family{Tab}: 23
        model{Tab}{Tab}: 49
        model name{Tab}: AMD EPYC 7V12 64-Core Processor
        stepping{Tab}: 0
        microcode{Tab}: 0xffffffff
        cpu MHz{Tab}{Tab}: 2445.437
        cache size{Tab}: 512 KB
        physical id{Tab}: 0
        siblings{Tab}: 4
        core id{Tab}{Tab}: 0
        cpu cores{Tab}: 4

        processor{Tab}: 1
        vendor_id{Tab}: AuthenticAMD
        model name{Tab}: AMD EPYC 7V12 64-Core Processor
        """;

    [Fact]
    public void TheRunnersFiles_GiveUbuntuNobleAndTheEpycWithFourCoresAndFourThreads()
    {
        using TestLayer t = Linux(Runner(), out IPlatformSystem system);

        OperatingSystemFacts os = FactFormulas.OperatingSystem(system.ReadOperatingSystem());
        ProcessorFacts cpu = FactFormulas.Processor(OperatingSystemType.Linux, system.ReadProcessor(), Architecture.X64);

        os.Type.Value.Should().Be(OperatingSystemType.Linux);
        os.Brand.Value.Should().Be("Ubuntu");
        os.Version.Value.Should().Be("24.04");
        os.ReleaseName.Value.Should().Be("noble");
        os.Kernel.Value.Should().Be("6.17.0-1011-azure");
        os.Build.Reason.Should().Be("os-release has no BUILD_ID.");
        cpu.MachineArchitecture.Value.Should().Be(Architecture.X64);
        cpu.ManufacturerRaw.Value.Should().Be("AuthenticAMD");
        cpu.Manufacturer.Value.Should().Be("AMD");
        cpu.ChipRaw.Value.Should().Be("AMD EPYC 7V12 64-Core Processor");
        cpu.Chip.Value.Should().Be("EPYC 7V12");
        cpu.PhysicalCores.Value.Should().Be(4);
        cpu.LogicalThreads.Value.Should().Be(4);
        cpu.PerformanceCores.State.Should().Be(MachineFactState.NotApplicable);
    }

    [Theory]
    [InlineData("0x41", "Arm")]
    [InlineData("0x51", "Qualcomm")]
    [InlineData("0x61", "Apple")]
    [InlineData("0xc0", "Ampere")]
    public void AnArmImplementer_NamesItsMaker(string implementer, string maker)
    {
        Dictionary<string, string> files = Runner();
        files[CpuInfo.Path] = $"processor\t: 0\nBogoMIPS\t: 50.00\nCPU implementer\t: {implementer}\nCPU architecture: 8\nCPU part\t: 0xd0c\n";
        files[LinuxSystem.KernelArchPath] = "aarch64\n";

        using TestLayer t = Linux(files, out IPlatformSystem system);
        ProcessorReading reading = system.ReadProcessor();

        reading.Vendor.Value.Should().Be(implementer);
        FactFormulas.Manufacturer(reading.Vendor).Value.Should().Be(maker);
        FactFormulas.MachineArchitecture(OperatingSystemType.Linux, reading.Architecture).Value.Should().Be(Architecture.Arm64);
        reading.Brand.Reason.Should().Be("/proc/cpuinfo has no model name.");
    }

    [Fact]
    public void AnIntelHybridProcessor_CountsItsEfficiencyAndPerformanceCores()
    {
        Dictionary<string, string> files = Runner();
        files[CpuTopology.OnlinePath] = "0-5";
        files[CpuTopology.CoreCpusPath] = "0-3";
        files[CpuTopology.AtomCpusPath] = "4-5";
        AddTopology(files, (0, 0), (1, 0), (2, 1), (3, 1), (4, 8), (5, 9));

        using TestLayer t = Linux(files, out IPlatformSystem system);
        ProcessorReading reading = system.ReadProcessor();

        reading.PhysicalCores.Value.Should().Be(4);
        reading.LogicalThreads.Value.Should().Be(6);
        reading.CoresByClass.Value.Should().Equal(2, 2);
    }

    [Fact]
    public void AnArmProcessor_CountsItsKindsOfCoreByCapacity()
    {
        Dictionary<string, string> files = Runner();
        files[CpuTopology.OnlinePath] = "0-7";
        AddTopology(files, (0, 0), (1, 1), (2, 2), (3, 3), (4, 4), (5, 5), (6, 6), (7, 7));
        for (int cpu = 0; cpu < 8; cpu++)
        {
            files[CpuTopology.CpuPath(cpu, "cpu_capacity")] = cpu < 6 ? "446" : "1024";
        }

        using TestLayer t = Linux(files, out IPlatformSystem system);
        ProcessorReading reading = system.ReadProcessor();

        reading.CoresByClass.Value.Should().Equal(6, 2);
        FactFormulas.PerformanceCores(reading.CoresByClass).Value.Should().Be(2);
        FactFormulas.EfficiencyCores(reading.CoresByClass).Value.Should().Be(6);
    }

    [Fact]
    public void NoOsReleaseFile_IsUnknownWithTheReason()
    {
        Dictionary<string, string> files = Runner();
        files.Remove(OsRelease.EtcPath);

        using TestLayer t = Linux(files, out IPlatformSystem system);
        OperatingSystemReading reading = system.ReadOperatingSystem();

        reading.Name.Reason.Should().Be("/etc/os-release is missing. /usr/lib/os-release is missing.");
        reading.Version.Reason.Should().Be(reading.Name.Reason);
    }

    [Fact]
    public void TheUsrLibOsRelease_IsReadWhenEtcHasNone()
    {
        Dictionary<string, string> files = Runner();
        files.Remove(OsRelease.EtcPath);
        files[OsRelease.UsrLibPath] = "NAME='Arch Linux'\nBUILD_ID=rolling\n";

        using TestLayer t = Linux(files, out IPlatformSystem system);
        OperatingSystemReading reading = system.ReadOperatingSystem();

        reading.Name.Value.Should().Be("Arch Linux");
        reading.Build.Value.Should().Be("rolling");
        reading.Version.Reason.Should().Be("os-release has no VERSION_ID.");
    }

    [Fact]
    public void NoKernelFilesOrTopology_AreUnknownWithTheReasons()
    {
        Dictionary<string, string> files = Runner();
        files.Remove(LinuxSystem.KernelReleasePath);
        files.Remove(LinuxSystem.KernelArchPath);
        files.Remove(CpuTopology.CpuPath(2, "topology/core_id"));

        using TestLayer t = Linux(files, out IPlatformSystem system);
        ProcessorReading processor = system.ReadProcessor();

        system.ReadOperatingSystem().Kernel.Reason.Should().Be("/proc/sys/kernel/osrelease is missing.");
        processor.Architecture.Reason.Should().Be("/proc/sys/kernel/arch is missing.");
        processor.PhysicalCores.Reason.Should().Be("/sys/devices/system/cpu/cpu2/topology/core_id is missing.");
        processor.CoresByClass.Reason.Should().Be(processor.PhysicalCores.Reason);
    }

    [Fact]
    public void NoProcessorFile_IsUnknownWithTheReason()
    {
        Dictionary<string, string> files = Runner();
        files.Remove(CpuInfo.Path);

        using TestLayer t = Linux(files, out IPlatformSystem system);
        ProcessorReading reading = system.ReadProcessor();

        reading.Vendor.Reason.Should().Be("/proc/cpuinfo is missing.");
        reading.Brand.Reason.Should().Be("/proc/cpuinfo is missing.");
    }

    [Theory]
    [InlineData("0-3,8,10-11", new[] { 0, 1, 2, 3, 8, 10, 11 })]
    [InlineData("0", new[] { 0 })]
    public void ACpuList_IsEveryProcessorItNames(string text, int[] cpus) =>
        CpuTopology.ParseCpuList(text).Should().Equal(cpus);

    [Theory]
    [InlineData("x")]
    [InlineData("3-1")]
    [InlineData("0-1-2")]
    public void ATextThatIsNoCpuList_IsNotRead(string text) =>
        CpuTopology.ParseCpuList(text).Should().BeNull();

    [Fact]
    public void OsReleaseValues_AreUnquoted() =>
        OsRelease.Parse("# comment\nNAME=\"Fedora \\\"Linux\\\"\"\nVERSION_ID=40\nVARIANT='Workstation Edition'\nBROKEN\n")
            .Should().Equal(
                new KeyValuePair<string, string>("NAME", "Fedora \"Linux\""),
                new KeyValuePair<string, string>("VERSION_ID", "40"),
                new KeyValuePair<string, string>("VARIANT", "Workstation Edition"));

    // The runner's files: Ubuntu 24.04 on four online logical processors, each its own core in package 0.
    private static Dictionary<string, string> Runner()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            [OsRelease.EtcPath] = RunnerOsRelease,
            [LinuxSystem.KernelReleasePath] = "6.17.0-1011-azure\n",
            [LinuxSystem.KernelArchPath] = "x86_64\n",
            [CpuInfo.Path] = RunnerCpuInfo,
            [CpuTopology.OnlinePath] = "0-3\n",
        };
        AddTopology(files, (0, 0), (1, 1), (2, 2), (3, 3));
        return files;
    }

    private static void AddTopology(Dictionary<string, string> files, params (int Cpu, int Core)[] cpus)
    {
        foreach ((int cpu, int core) in cpus)
        {
            files[CpuTopology.CpuPath(cpu, "topology/physical_package_id")] = "0\n";
            files[CpuTopology.CpuPath(cpu, "topology/core_id")] = core.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n";
        }
    }

    // A layer whose file system is empty but for the given files, and the Linux system reading it; dispose the layer.
    private static TestLayer Linux(Dictionary<string, string> files, out IPlatformSystem system)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Fail).Shared<ISystemFiles>(_ => new SystemFiles());
        FileSystemOverlay fs = t.FakeFileSystem();
        foreach ((string path, string text) in files)
        {
            fs.Handle(path, (operation, passThrough) => operation switch
            {
                FileSystemOperation.Exists => true,
                FileSystemOperation.ReadAllText => text,
                _ => passThrough(),
            });
        }

        system = new LinuxSystem();
        return t;
    }
}
