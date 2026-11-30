// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The DMI product name the Linux kernel publishes (<c>/sys/devices/virtual/dmi/id/product_name</c>), read through the owned
/// file reader: trimmed, or <see langword="null"/> when the file is absent, empty or unreadable.
/// </summary>
internal sealed class DmiProductName
{
    /// <summary>The kernel's DMI product name file.</summary>
    internal const string Path = "/sys/devices/virtual/dmi/id/product_name";

    private readonly IFileReader _files;

    /// <summary>Initializes a new instance of the <see cref="DmiProductName"/> class over the owned file reader.</summary>
    /// <param name="files">The owned file reader.</param>
    internal DmiProductName(IFileReader files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    /// <summary>Reads the product name.</summary>
    /// <returns>The trimmed product name, or <see langword="null"/> when there is none to read.</returns>
    internal string? Read()
    {
        try
        {
            if (!_files.Exists(Path))
            {
                return null;
            }

            string name = _files.ReadAllText(Path).Trim();
            return name.Length == 0 ? null : name;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
