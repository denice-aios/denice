// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The platform's system information, read by each OS's one owner of those system calls: the macOS sysctls, the Windows
/// registry, SMBIOS and processor calls, the Linux kernel's files (DMI, os-release, <c>/proc</c> and <c>/sys</c>). These
/// are the raw readings; <see cref="IMachineFacts"/> turns them into facts.
/// </summary>
public interface IPlatformSystem
{
    /// <summary>Gets the machine model, such as <c>Macmini8,1</c>.</summary>
    /// <returns>The model, or <see langword="null"/> when the OS does not report one.</returns>
    string? GetMachineModel();

    /// <summary>Reads the operating system values. Never throws: a failed read is Unknown with the reason.</summary>
    /// <returns>The operating system readings.</returns>
    OperatingSystemReading ReadOperatingSystem();

    /// <summary>Reads the processor values. Never throws: a failed read is Unknown with the reason.</summary>
    /// <returns>The processor readings.</returns>
    ProcessorReading ReadProcessor();
}
