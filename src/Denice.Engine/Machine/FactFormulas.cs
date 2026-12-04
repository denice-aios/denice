// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.Engine.Machine;

/// <summary>
/// The one table of formulas that turns the raw system readings into machine facts (machine-facts.html, "Derived
/// facts, by formula"): release, brand, winver, arch, maker, chip and perf. Each mapping is rows of data, so a new OS
/// release or a new maker is one new row. A formula covers the systems its page row names; on the others the fact is
/// the system's own reading. An input that is not in a table gives Unknown with the reason, never a guess; an Unknown
/// input passes its reason on.
/// </summary>
internal static class FactFormulas
{
    /// <summary>The cleaned maker of a raw maker no row names; the raw value is kept beside it.</summary>
    internal const string OtherMaker = "Other";

    private const string AppleBrandPrefix = "Apple ";
    private const string AppleMaker = "Apple";
    private const string WindowsWorkstation = "WinNT";
    private const int FirstWindows11Build = 22000;
    private const string CoreCountSuffix = "-Core";
    private const string GenerationWord = "Gen";

    // release: the macOS major version to its release name (Apple: "Find out which macOS your Mac is using").
    private static readonly FrozenDictionary<int, string> MacReleaseNames = new Dictionary<int, string>
    {
        [27] = "Golden Gate",
        [26] = "Tahoe",
        [15] = "Sequoia",
        [14] = "Sonoma",
        [13] = "Ventura",
        [12] = "Monterey",
        [11] = "Big Sur",
    }.ToFrozenDictionary();

    // brand: a Windows server build to its brand (Windows Server release information: OS builds 26100, 20348, 17763,
    // 14393). A workstation is Windows 11 from build 22000 (version 21H2, the first), Windows 10 below it.
    private static readonly FrozenDictionary<int, string> WindowsServerBrands = new Dictionary<int, string>
    {
        [14393] = "Windows Server 2016",
        [17763] = "Windows Server 2019",
        [20348] = "Windows Server 2022",
        [26100] = "Windows Server 2025",
    }.ToFrozenDictionary();

    // arch: each system's raw machine reading to the machine architecture. macOS reads hw.optional.arm64; any other
    // value, or no such key, is the "otherwise" row (x64). Windows reads IsWow64Process2's native machine
    // (IMAGE_FILE_MACHINE_AMD64 0x8664, IMAGE_FILE_MACHINE_ARM64 0xAA64); Linux the uname -m machine.
    private static readonly FrozenDictionary<OperatingSystemType, FrozenDictionary<string, Architecture>> ArchitectureRows =
        new Dictionary<OperatingSystemType, FrozenDictionary<string, Architecture>>
        {
            [OperatingSystemType.MacOS] = Rows(("1", Architecture.Arm64)),
            [OperatingSystemType.Windows] = Rows(("0x8664", Architecture.X64), ("0xAA64", Architecture.Arm64)),
            [OperatingSystemType.Linux] = Rows(("x86_64", Architecture.X64), ("aarch64", Architecture.Arm64)),
        }.ToFrozenDictionary();

    // maker: the raw maker to the cleaned maker: the Intel and AMD CPUID vendor strings and the Arm MIDR_EL1 implementer
    // codes. An Apple chip has no vendor; its brand text "Apple ..." names it.
    private static readonly FrozenDictionary<string, string> MakerRows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["GenuineIntel"] = "Intel",
        ["AuthenticAMD"] = "AMD",
        ["0x41"] = "Arm",
        ["0x51"] = "Qualcomm",
        ["0x61"] = "Apple",
        ["0xC0"] = "Ampere",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    // chip: the trademark marks taken out of the brand string, the maker words taken off, and the words that end the
    // model (everything from the first of them on is taken off): "Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz" is
    // "Core i9-9980HK", "AMD EPYC 7V12 64-Core Processor" is "EPYC 7V12".
    private static readonly ImmutableArray<string> TrademarkMarks = ["(R)", "(TM)", "®", "™"];

    private static readonly FrozenSet<string> MakerWords =
        new[] { "Intel", "AMD", "Apple", "Qualcomm", "Arm", "Ampere" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ModelEndWords =
        new[] { "CPU", "Processor", "@", "w/", "with", "-" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Derives the operating system facts from the operating system readings.</summary>
    /// <param name="reading">The operating system readings.</param>
    /// <returns>The operating system facts.</returns>
    internal static OperatingSystemFacts OperatingSystem(OperatingSystemReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return new OperatingSystemFacts(
            new MachineFact<OperatingSystemType>(reading.Type),
            Brand(reading),
            ReleaseName(reading),
            Version(reading),
            reading.Build,
            reading.Kernel);
    }

    /// <summary>Derives the processor facts from the processor readings and Denice's own architecture.</summary>
    /// <param name="system">The operating system the readings come from.</param>
    /// <param name="reading">The processor readings.</param>
    /// <param name="deniceArchitecture">The architecture Denice runs as.</param>
    /// <returns>The processor facts.</returns>
    internal static ProcessorFacts Processor(OperatingSystemType system, ProcessorReading reading, Architecture deniceArchitecture)
    {
        ArgumentNullException.ThrowIfNull(reading);
        MachineFact<string> manufacturerRaw = ManufacturerRaw(reading);
        return new ProcessorFacts(
            MachineArchitecture(system, reading.Architecture),
            new MachineFact<Architecture>(deniceArchitecture),
            manufacturerRaw,
            Manufacturer(manufacturerRaw),
            reading.Brand,
            Chip(reading.Brand),
            reading.PhysicalCores,
            reading.LogicalThreads,
            PerformanceCores(reading.CoresByClass),
            EfficiencyCores(reading.CoresByClass));
    }

    /// <summary>release: the macOS release name from the major version; elsewhere the system's own release name.</summary>
    /// <param name="reading">The operating system readings.</param>
    /// <returns>The release name.</returns>
    internal static MachineFact<string> ReleaseName(OperatingSystemReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Type != OperatingSystemType.MacOS)
        {
            return reading.ReleaseName;
        }

        return Derive(reading.Version, version =>
        {
            string majorText = version.Split('.')[0];
            if (!int.TryParse(majorText, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
            {
                return Unknown<string>($"macOS version {version} has no major version number.");
            }

            return MacReleaseNames.TryGetValue(major, out string? name)
                ? new MachineFact<string>(name)
                : Unknown<string>(string.Create(CultureInfo.InvariantCulture, $"macOS {major} is not in Denice's release-name table."));
        });
    }

    /// <summary>
    /// brand: the Windows brand from the product type and the build (a workstation is Windows 10 or 11 by build, a
    /// server is named by its build); elsewhere the system's own name.
    /// </summary>
    /// <param name="reading">The operating system readings.</param>
    /// <returns>The brand.</returns>
    internal static MachineFact<string> Brand(OperatingSystemReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Type != OperatingSystemType.Windows)
        {
            return reading.Name;
        }

        return Derive(reading.ProductType, productType => Derive(WindowsBuildNumber(reading.Build), build =>
        {
            if (string.Equals(productType, WindowsWorkstation, StringComparison.OrdinalIgnoreCase))
            {
                return new MachineFact<string>(build >= FirstWindows11Build ? "Windows 11" : "Windows 10");
            }

            return WindowsServerBrands.TryGetValue(build, out string? brand)
                ? new MachineFact<string>(brand)
                : Unknown<string>(string.Create(CultureInfo.InvariantCulture, $"Windows Server build {build} is not in Denice's brand table."));
        }));
    }

    /// <summary>winver: the Windows version number, <c>10.0.&lt;build&gt;.&lt;UBR&gt;</c>; elsewhere the system's own
    /// version number. With no UBR it is <c>10.0.&lt;build&gt;</c>.</summary>
    /// <param name="reading">The operating system readings.</param>
    /// <returns>The version number.</returns>
    internal static MachineFact<string> Version(OperatingSystemReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Type != OperatingSystemType.Windows)
        {
            return reading.Version;
        }

        return Derive(reading.Build, build => new MachineFact<string>(reading.UpdateRevision.State == MachineFactState.Known
            ? string.Create(CultureInfo.InvariantCulture, $"10.0.{build}.{reading.UpdateRevision.Value}")
            : $"10.0.{build}"));
    }

    /// <summary>arch: the machine's own architecture from the system's raw machine reading.</summary>
    /// <param name="system">The operating system the reading comes from.</param>
    /// <param name="raw">The raw machine reading.</param>
    /// <returns>The machine architecture.</returns>
    internal static MachineFact<Architecture> MachineArchitecture(OperatingSystemType system, MachineFact<string> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        FrozenDictionary<string, Architecture> rows = ArchitectureRows[system];
        if (system == OperatingSystemType.MacOS)
        {
            return new MachineFact<Architecture>(raw.State == MachineFactState.Known && rows.TryGetValue(raw.Value!, out Architecture arm)
                ? arm
                : Architecture.X64);
        }

        return Derive(raw, machine => rows.TryGetValue(machine, out Architecture architecture)
            ? new MachineFact<Architecture>(architecture)
            : Unknown<Architecture>($"The machine type {machine} is not in Denice's architecture table."));
    }

    /// <summary>The raw maker: the system's vendor, or on an Apple chip (which has no vendor) its brand text.</summary>
    /// <param name="reading">The processor readings.</param>
    /// <returns>The raw maker.</returns>
    internal static MachineFact<string> ManufacturerRaw(ProcessorReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        bool appleBrand = reading.Brand.State == MachineFactState.Known
            && reading.Brand.Value!.StartsWith(AppleBrandPrefix, StringComparison.Ordinal);
        return reading.Vendor.State != MachineFactState.Known && appleBrand ? reading.Brand : reading.Vendor;
    }

    /// <summary>maker: the cleaned maker from the raw maker; a raw maker no row names is <see cref="OtherMaker"/>.</summary>
    /// <param name="raw">The raw maker.</param>
    /// <returns>The cleaned maker.</returns>
    internal static MachineFact<string> Manufacturer(MachineFact<string> raw) => Derive(raw, maker =>
    {
        if (MakerRows.TryGetValue(maker, out string? cleaned))
        {
            return new MachineFact<string>(cleaned);
        }

        return new MachineFact<string>(maker.StartsWith(AppleBrandPrefix, StringComparison.Ordinal) ? AppleMaker : OtherMaker);
    });

    /// <summary>
    /// chip: the brand string without the trademark marks, the maker (and a generation such as "13th Gen") and the words
    /// after the model.
    /// </summary>
    /// <param name="brand">The brand string.</param>
    /// <returns>The chip's short name.</returns>
    internal static MachineFact<string> Chip(MachineFact<string> brand) => Derive(brand, text =>
    {
        string unmarked = TrademarkMarks.Aggregate(text, (current, mark) => current.Replace(mark, " ", StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> model = unmarked
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeWhile(word => !IsModelEnd(word))
            .Where(word => !MakerWords.Contains(word) && !IsGeneration(word));
        string chip = string.Join(' ', model);
        return chip.Length == 0
            ? Unknown<string>($"The brand string \"{text}\" names no model.")
            : new MachineFact<string>(chip);
    });

    /// <summary>perf: the physical cores of the highest kind of core; does-not-apply with one kind.</summary>
    /// <param name="coresByClass">The physical cores of each kind, lowest-performance kind first.</param>
    /// <returns>The performance cores.</returns>
    internal static MachineFact<int> PerformanceCores(MachineFact<ImmutableArray<int>> coresByClass) =>
        CoreClasses(coresByClass, classes => classes[^1]);

    /// <summary>perf: the physical cores of every kind below the highest; does-not-apply with one kind.</summary>
    /// <param name="coresByClass">The physical cores of each kind, lowest-performance kind first.</param>
    /// <returns>The efficiency cores.</returns>
    internal static MachineFact<int> EfficiencyCores(MachineFact<ImmutableArray<int>> coresByClass) =>
        CoreClasses(coresByClass, classes => classes.Take(classes.Length - 1).Sum());

    private static MachineFact<int> CoreClasses(MachineFact<ImmutableArray<int>> coresByClass, Func<ImmutableArray<int>, int> count)
    {
        ArgumentNullException.ThrowIfNull(coresByClass);
        return Derive(coresByClass, classes => classes.Length < 2
            ? new MachineFact<int>(MachineFactState.NotApplicable, null)
            : new MachineFact<int>(count(classes)));
    }

    private static MachineFact<int> WindowsBuildNumber(MachineFact<string> build) => Derive(build, text =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? new MachineFact<int>(number)
            : Unknown<int>($"The Windows build {text} is not a number."));

    private static bool IsModelEnd(string word) =>
        ModelEndWords.Contains(word)
        || (word.EndsWith(CoreCountSuffix, StringComparison.OrdinalIgnoreCase)
            && word.Length > CoreCountSuffix.Length
            && word[..^CoreCountSuffix.Length].All(char.IsAsciiDigit));

    // "13th Gen" in "13th Gen Intel(R) Core(TM) i7-13700H": the generation, not the model.
    private static bool IsGeneration(string word) =>
        string.Equals(word, GenerationWord, StringComparison.OrdinalIgnoreCase)
        || (word.Length > 2 && word[..^2].All(char.IsAsciiDigit) && char.IsAsciiLetter(word[^1]) && char.IsAsciiLetter(word[^2]));

    // A formula over a known input; an Unknown or does-not-apply input passes on as it is.
    private static MachineFact<TResult> Derive<TInput, TResult>(MachineFact<TInput> input, Func<TInput, MachineFact<TResult>> formula)
        where TInput : notnull
        where TResult : notnull =>
        input.State == MachineFactState.Known ? formula(input.Value!) : new MachineFact<TResult>(input.State, input.Reason);

    private static MachineFact<T> Unknown<T>(string reason)
        where T : notnull => new(MachineFactState.Unknown, reason);

    private static FrozenDictionary<string, Architecture> Rows(params (string Raw, Architecture Architecture)[] rows) =>
        rows.ToFrozenDictionary(row => row.Raw, row => row.Architecture, StringComparer.OrdinalIgnoreCase);
}
