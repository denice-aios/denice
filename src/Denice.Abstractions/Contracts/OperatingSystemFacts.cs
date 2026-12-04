// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>The operating system facts (<see cref="IMachineFacts.OperatingSystem"/>): what the OS card shows.</summary>
/// <param name="Type">The operating system.</param>
/// <param name="Brand">The brand, such as <c>macOS</c>, <c>Windows 11</c>, <c>Windows Server 2022</c> or
/// <c>Ubuntu</c>.</param>
/// <param name="ReleaseName">The release name, such as <c>Tahoe</c>, <c>23H2</c> or <c>noble</c>.</param>
/// <param name="Version">The version number, such as <c>26.6.2</c>, <c>10.0.20348.5873</c> or <c>24.04</c>.</param>
/// <param name="Build">The build, such as <c>25G83</c> or <c>20348</c>.</param>
/// <param name="UpdateRevision">The Windows update build revision (<c>UBR</c>), such as <c>5873</c>: Unknown with its
/// reason when it could not be read; does-not-apply elsewhere.</param>
/// <param name="Kernel">The kernel version, such as <c>25.6.0</c> (Darwin) or <c>6.17.0-1011-azure</c> (Linux).</param>
public sealed record OperatingSystemFacts(
    MachineFact<OperatingSystemType> Type,
    MachineFact<string> Brand,
    MachineFact<string> ReleaseName,
    MachineFact<string> Version,
    MachineFact<string> Build,
    MachineFact<int> UpdateRevision,
    MachineFact<string> Kernel);
