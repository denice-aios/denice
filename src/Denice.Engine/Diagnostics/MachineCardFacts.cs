// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The Diagnostics cards' facts, read from Denice's one place that answers machine questions (<see cref="IMachineFacts"/>,
/// Tim: "make this the central location of how we answer these questions"). The cards' lines follow diagnostics.html:
/// the OS card names the OS and its major version ("macOS 26", "Windows 11", "Ubuntu 24.04") with the release name as
/// its subscript, then the full version ("26.6.2 (25G83)"), then the kernel ("Darwin 25.6.0", "NT 10.0.20348",
/// "Linux 6.17.0-1011-azure"); the CPU card names the chip, its cores and threads, and the machine's architecture. A
/// fact with no value is sent as Unknown with its reason; a fact that does not apply is not sent.
/// </summary>
public static class MachineCardFacts
{
    /// <summary>The reason a card line has no value when the fact it needs does not apply on this system.</summary>
    internal const string DoesNotApply = "It does not apply on this system.";

    private static readonly FrozenDictionary<string, LogoBrand> MakerLogos = new Dictionary<string, LogoBrand>(StringComparer.Ordinal)
    {
        ["Intel"] = LogoBrand.Intel,
        ["AMD"] = LogoBrand.Amd,
        ["Apple"] = LogoBrand.Apple,
        ["Qualcomm"] = LogoBrand.Qualcomm,
        ["Arm"] = LogoBrand.Arm,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Reads the facts every card draws, from the machine's facts (<see cref="IMachineFacts"/>).</summary>
    /// <param name="os">The operating system facts.</param>
    /// <param name="cpu">The processor facts.</param>
    /// <returns>The cards' facts.</returns>
    public static DiagnosticsFacts Read(OperatingSystemFacts os, ProcessorFacts cpu) => new(Os(os), Cpu(cpu));

    /// <summary>Reads the OS card's lines from the operating system facts.</summary>
    /// <param name="os">What the machine reports about its operating system.</param>
    /// <returns>The lines the OS card draws.</returns>
    internal static OsFacts Os(OperatingSystemFacts os)
    {
        ArgumentNullException.ThrowIfNull(os);
        OperatingSystemType type = os.Type.Value;
        return type switch
        {
            OperatingSystemType.MacOS => new OsFacts(
                Join(os.Brand, os.Version, (brand, version) => $"{brand} {version.Split('.')[0]}"),
                Join(os.Version, os.Build, (version, build) => $"{version} ({build})"),
                Card(os.Kernel, kernel => "Darwin " + kernel),
                LogoBrand.Apple,
                Optional(os.ReleaseName)),
            OperatingSystemType.Windows => new OsFacts(
                Card(os.Brand, brand => brand),
                Card(os.Version, version => version),
                Card(os.Kernel, build => "NT 10.0." + build),
                LogoBrand.Windows,
                Optional(os.ReleaseName),
                Card(os.UpdateRevision, Count)),
            _ => new OsFacts(
                Join(os.Brand, os.Version, (brand, version) => $"{brand} {version}"),
                Card(os.Version, version => version),
                Card(os.Kernel, kernel => "Linux " + kernel),
                os.Brand.State == MachineFactState.Known && string.Equals(os.Brand.Value, "Ubuntu", StringComparison.Ordinal) ? LogoBrand.Ubuntu : LogoBrand.Tux,
                Optional(os.ReleaseName)),
        };
    }

    /// <summary>Reads the CPU card's lines from the processor facts.</summary>
    /// <param name="cpu">What the machine reports about its processor.</param>
    /// <returns>The lines the CPU card draws.</returns>
    internal static CpuFacts Cpu(ProcessorFacts cpu)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        LogoBrand? logo = cpu.Manufacturer.State == MachineFactState.Known && MakerLogos.TryGetValue(cpu.Manufacturer.Value!, out LogoBrand brand)
            ? brand
            : null;
        return new CpuFacts(
            Card(cpu.Manufacturer, maker => maker),
            Card(cpu.Chip, chip => chip),
            Card(cpu.PhysicalCores, Count),
            Card(cpu.LogicalThreads, Count),
            Card(cpu.MachineArchitecture, ArchitectureName),
            logo,
            Optional(cpu.ChipRaw));
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    // The architecture as the card writes it: "x64", "arm64".
    private static string ArchitectureName(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => architecture.ToString(),
    };

    // A card line from one fact: its value as the line writes it, or Unknown with the fact's reason.
    private static CardFact Card<T>(MachineFact<T> fact, Func<T, string> line)
        where T : notnull => fact.State == MachineFactState.Known ? CardFact.Known(line(fact.Value!)) : CardFact.Missing(fact.Reason ?? DoesNotApply);

    // A card line from two facts: Unknown with the first missing one's reason.
    private static CardFact Join(MachineFact<string> first, MachineFact<string> second, Func<string, string, string> line)
    {
        if (first.State != MachineFactState.Known)
        {
            return CardFact.Missing(first.Reason ?? DoesNotApply);
        }

        return second.State == MachineFactState.Known ? CardFact.Known(line(first.Value!, second.Value!)) : CardFact.Missing(second.Reason ?? DoesNotApply);
    }

    // An optional card line: not sent when the fact does not apply.
    private static CardFact? Optional(MachineFact<string> fact) =>
        fact.State == MachineFactState.NotApplicable ? null : Card(fact, value => value);
}
