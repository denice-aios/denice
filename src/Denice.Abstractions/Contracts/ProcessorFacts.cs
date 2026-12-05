// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Abstractions.Contracts;

/// <summary>The processor facts (<see cref="IMachineFacts.Processor"/>): what the CPU card shows.</summary>
/// <param name="MachineArchitecture">The machine's own architecture (<see cref="Architecture.X64"/> or
/// <see cref="Architecture.Arm64"/>), which can differ from Denice's when Denice runs emulated.</param>
/// <param name="DeniceArchitecture">The architecture Denice itself runs as.</param>
/// <param name="ManufacturerRaw">The manufacturer as the system gives it, such as <c>GenuineIntel</c>; on an Apple chip,
/// the brand text.</param>
/// <param name="Manufacturer">The manufacturer, cleaned: <c>Intel</c>, <c>AMD</c>, <c>Apple</c>, <c>Qualcomm</c>,
/// <c>Arm</c>, <c>Ampere</c>, or <c>Other</c> (the raw value kept in <paramref name="ManufacturerRaw"/>).</param>
/// <param name="ChipRaw">The whole brand string, such as <c>AMD EPYC 7V12 64-Core Processor</c>.</param>
/// <param name="Chip">The chip's short name: the brand string without the maker and the words after the model, such as
/// <c>EPYC 7V12</c>.</param>
/// <param name="PhysicalCores">The number of physical cores.</param>
/// <param name="LogicalThreads">The number of logical processors (threads).</param>
/// <param name="PerformanceCores">The number of performance cores; does-not-apply with one kind of core.</param>
/// <param name="EfficiencyCores">The number of efficiency cores; does-not-apply with one kind of core.</param>
public sealed record ProcessorFacts(
    MachineFact<Architecture> MachineArchitecture,
    MachineFact<Architecture> DeniceArchitecture,
    MachineFact<string> ManufacturerRaw,
    MachineFact<string> Manufacturer,
    MachineFact<string> ChipRaw,
    MachineFact<string> Chip,
    MachineFact<int> PhysicalCores,
    MachineFact<int> LogicalThreads,
    MachineFact<int> PerformanceCores,
    MachineFact<int> EfficiencyCores);
