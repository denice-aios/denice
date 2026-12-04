// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Helpers;

/// <summary>Creates the helper starter for an installation, launching each helper as a child process.</summary>
internal sealed partial class LinuxHelperProcesses
{
    /// <summary>Creates the helper starter for the installation at a base directory.</summary>
    /// <param name="baseDirectory">The application's base directory; helpers are started from its helper directory only.</param>
    /// <returns>The helper starter.</returns>
    internal static IPlatformHelperProcesses Create(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        return Create(Path.Combine(baseDirectory, DirectoryName), LinuxHelperProcess.Start);
    }
}
