// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// A file system's configurable limits and options read with <c>pathconf(2)</c>: the one owner of libc's <c>pathconf</c> in
/// the native owner table. The macOS half of the POSIX file system asks it whether a path's file system is case-sensitive.
/// </summary>
public interface IPathConfiguration
{
    /// <summary>Reads one configuration value of the file system backing <paramref name="path"/>.</summary>
    /// <param name="path">The path whose file system is asked.</param>
    /// <param name="name">The pathconf name (for example <c>_PC_CASE_SENSITIVE</c>, 11 on macOS).</param>
    /// <returns>The value, or <see langword="null"/> when the file system cannot answer (pathconf returned -1).</returns>
    long? Read(string path, int name);
}
