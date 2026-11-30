// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The Linux <see cref="IPlatformSystem"/>: the machine model is the DMI product name the kernel publishes, read through
/// the owned file reader. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class LinuxSystem : IPlatformSystem
{
    private readonly DmiProductName _productName;

    // Private constructor (Wall 1): only this class's own factories construct it.
    private LinuxSystem(DmiProductName productName) => _productName = productName;

    /// <inheritdoc />
    public string? GetMachineModel() => _productName.Read();

    /// <summary>Creates the Linux system information over the owned file reader.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => Create(new DmiProductName(CrossPlatformAdapters.Create().FileReader));

    /// <summary>Creates the Linux system information over a DMI product name reader.</summary>
    /// <param name="productName">Reads the DMI product name.</param>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create(DmiProductName productName)
    {
        ArgumentNullException.ThrowIfNull(productName);
        return new LinuxSystem(productName);
    }
}
