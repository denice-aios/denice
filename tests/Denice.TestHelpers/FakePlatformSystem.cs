// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// System information with no OS behind it: it reports the machine model and the operating system and processor readings
/// the test chose. With no readings chosen, every reading is Unknown with the reason "No reading was supplied.".
/// </summary>
public sealed class FakePlatformSystem : IPlatformSystem
{
    /// <summary>The reason every reading a test did not choose gives.</summary>
    public const string NotSupplied = "No reading was supplied.";

    private readonly string? _machineModel;
    private readonly OperatingSystemReading _operatingSystem;
    private readonly ProcessorReading _processor;

    private FakePlatformSystem(string? machineModel, OperatingSystemReading operatingSystem, ProcessorReading processor)
    {
        _machineModel = machineModel;
        _operatingSystem = operatingSystem;
        _processor = processor;
    }

    /// <summary>Creates system information that reports a chosen machine model and no other reading.</summary>
    /// <param name="machineModel">The model, or <see langword="null"/> for an OS that reports none.</param>
    /// <returns>The fake system information.</returns>
    public static IPlatformSystem Create(string? machineModel) =>
        Create(machineModel, UnknownOperatingSystem(OperatingSystemType.Linux), UnknownProcessor());

    /// <summary>Creates system information that reports chosen readings.</summary>
    /// <param name="machineModel">The model, or <see langword="null"/> for an OS that reports none.</param>
    /// <param name="operatingSystem">The operating system readings.</param>
    /// <param name="processor">The processor readings.</param>
    /// <returns>The fake system information.</returns>
    public static IPlatformSystem Create(string? machineModel, OperatingSystemReading operatingSystem, ProcessorReading processor)
    {
        ArgumentNullException.ThrowIfNull(operatingSystem);
        ArgumentNullException.ThrowIfNull(processor);
        return new FakePlatformSystem(machineModel, operatingSystem, processor);
    }

    /// <summary>Operating system readings of the given system, every value Unknown with <see cref="NotSupplied"/>.</summary>
    /// <param name="type">The operating system.</param>
    /// <returns>The readings.</returns>
    public static OperatingSystemReading UnknownOperatingSystem(OperatingSystemType type) => new(
        type,
        Unknown<string>(),
        Unknown<string>(),
        Unknown<string>(),
        Unknown<string>(),
        Unknown<string>(),
        Unknown<int>(),
        Unknown<string>());

    /// <summary>Processor readings with every value Unknown with <see cref="NotSupplied"/>.</summary>
    /// <returns>The readings.</returns>
    public static ProcessorReading UnknownProcessor() => new(
        Unknown<string>(),
        Unknown<string>(),
        Unknown<string>(),
        Unknown<int>(),
        Unknown<int>(),
        Unknown<ImmutableArray<int>>());

    /// <inheritdoc />
    public string? GetMachineModel() => _machineModel;

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem() => _operatingSystem;

    /// <inheritdoc />
    public ProcessorReading ReadProcessor() => _processor;

    private static MachineFact<T> Unknown<T>()
        where T : notnull => new(MachineFactState.Unknown, NotSupplied);
}
