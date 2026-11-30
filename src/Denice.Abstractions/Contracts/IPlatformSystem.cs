// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The platform's system information, read by each OS's one owner of those system calls: the macOS <c>hw.model</c>
/// sysctl, the Linux DMI product name, the Windows SMBIOS system product name.
/// </summary>
public interface IPlatformSystem
{
    /// <summary>Gets the machine model, such as <c>Macmini8,1</c>.</summary>
    /// <returns>The model, or <see langword="null"/> when the OS does not report one.</returns>
    string? GetMachineModel();
}
