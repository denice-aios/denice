// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The operating system values one system read gives (<see cref="IPlatformSystem.ReadOperatingSystem"/>), before any
/// formula. A value the system has no call for is does-not-apply; a value whose read failed is Unknown with the reason.
/// The <see cref="IMachineFacts"/> formulas turn these readings into the operating system facts.
/// </summary>
/// <param name="Type">The operating system.</param>
/// <param name="Name">The system's own name for itself: <c>macOS</c>, or the os-release <c>NAME</c> on Linux;
/// does-not-apply on Windows, whose brand is a formula.</param>
/// <param name="ProductType">The Windows product type (<c>WinNT</c> for a workstation; <c>ServerNT</c> or
/// <c>LanmanNT</c> for a server); does-not-apply elsewhere.</param>
/// <param name="ReleaseName">The release name the system reports: <c>DisplayVersion</c> on Windows,
/// <c>VERSION_CODENAME</c> on Linux; does-not-apply on macOS, whose release name is a formula.</param>
/// <param name="Version">The version number the system reports: <c>kern.osproductversion</c> on macOS,
/// <c>VERSION_ID</c> on Linux; does-not-apply on Windows, whose version number is a formula.</param>
/// <param name="Build">The build: <c>kern.osversion</c> on macOS, <c>CurrentBuild</c> on Windows, <c>BUILD_ID</c> on
/// Linux.</param>
/// <param name="UpdateRevision">The Windows update build revision (<c>UBR</c>); does-not-apply elsewhere.</param>
/// <param name="Kernel">The kernel version: <c>kern.osrelease</c> (Darwin) on macOS, the build (NT) on Windows,
/// <c>/proc/sys/kernel/osrelease</c> on Linux.</param>
public sealed record OperatingSystemReading(
    OperatingSystemType Type,
    MachineFact<string> Name,
    MachineFact<string> ProductType,
    MachineFact<string> ReleaseName,
    MachineFact<string> Version,
    MachineFact<string> Build,
    MachineFact<int> UpdateRevision,
    MachineFact<string> Kernel);
