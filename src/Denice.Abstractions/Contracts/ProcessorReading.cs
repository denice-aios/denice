// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The processor values one system read gives (<see cref="IPlatformSystem.ReadProcessor"/>), before any formula. A
/// value whose read failed is Unknown with the reason. The <see cref="IMachineFacts"/> formulas turn these readings into
/// the processor facts.
/// </summary>
/// <param name="Architecture">The machine's own architecture, as the system gives it: the <c>hw.optional.arm64</c>
/// value on macOS (Unknown on a Mac with no such key), the native machine from <c>IsWow64Process2</c> as hexadecimal
/// (<c>0x8664</c>) on Windows, the <c>uname -m</c> machine (<c>x86_64</c>) on Linux.</param>
/// <param name="Vendor">The processor's vendor as the system gives it: <c>machdep.cpu.vendor</c> on macOS (Unknown on
/// an Apple chip), the registry <c>VendorIdentifier</c> on Windows, the <c>/proc/cpuinfo</c> <c>vendor_id</c> or, on
/// ARM, the <c>CPU implementer</c> code (<c>0x41</c>) on Linux.</param>
/// <param name="Brand">The processor's brand string, such as <c>Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz</c>.</param>
/// <param name="PhysicalCores">The number of physical cores.</param>
/// <param name="LogicalThreads">The number of logical processors (threads).</param>
/// <param name="CoresByClass">The number of physical cores of each kind of core, from the lowest-performance kind to
/// the highest; one entry on a machine with one kind of core.</param>
public sealed record ProcessorReading(
    MachineFact<string> Architecture,
    MachineFact<string> Vendor,
    MachineFact<string> Brand,
    MachineFact<int> PhysicalCores,
    MachineFact<int> LogicalThreads,
    MachineFact<ImmutableArray<int>> CoresByClass);
