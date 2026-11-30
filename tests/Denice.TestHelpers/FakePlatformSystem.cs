// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>System information with no OS behind it: it reports the machine model the test chose.</summary>
public sealed class FakePlatformSystem : IPlatformSystem
{
    private readonly string? _machineModel;

    private FakePlatformSystem(string? machineModel) => _machineModel = machineModel;

    /// <summary>Creates system information that reports a chosen machine model.</summary>
    /// <param name="machineModel">The model, or <see langword="null"/> for an OS that reports none.</param>
    /// <returns>The fake system information.</returns>
    public static IPlatformSystem Create(string? machineModel) => new FakePlatformSystem(machineModel);

    /// <inheritdoc />
    public string? GetMachineModel() => _machineModel;
}
