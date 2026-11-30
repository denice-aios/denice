// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// The Linux <see cref="IPlatformSystem"/>: reads the machine model from the DMI product name the kernel publishes, through
/// the owned file reader. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class LinuxSystem : IPlatformSystem
{
    private const string ProductNamePath = "/sys/devices/virtual/dmi/id/product_name";
    private readonly IFileReader _files;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private LinuxSystem(IFileReader files) => _files = files;

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        try
        {
            if (!_files.Exists(ProductNamePath))
            {
                return null;
            }

            string model = _files.ReadAllText(ProductNamePath).Trim();
            return model.Length == 0 ? null : model;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Creates the Linux system information over the owned file reader.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new LinuxSystem(CrossPlatformAdapters.Create().FileReader);
}
