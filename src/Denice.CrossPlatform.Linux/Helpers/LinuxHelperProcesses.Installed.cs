// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Helpers;

/// <summary>Creates the helper starter for an installation, launching each helper as a child process.</summary>
internal sealed partial class LinuxHelperProcesses
{
    /// <summary>Creates the helper starter for the installation at a base directory.</summary>
    /// <param name="baseDirectory">The application's base directory; helpers are started from its helper directory only.</param>
    /// <param name="files">The file system the helper's presence is checked in.</param>
    /// <returns>The helper starter.</returns>
    internal static IPlatformHelperProcesses Create(string baseDirectory, IFileSystem files)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        return Create(Path.Combine(baseDirectory, DirectoryName), files, LinuxHelperProcess.Start);
    }
}
