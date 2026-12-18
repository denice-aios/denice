// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The <see cref="IPathConfiguration"/> owner: reads file-system configuration values with libc's <c>pathconf</c>. It is
/// <c>internal</c>, made only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed partial class PathConfiguration : IPathConfiguration
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PathConfiguration"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal PathConfiguration()
    {
    }

    /// <inheritdoc />
    public long? Read(string path, int name)
    {
        long value = PathConf(path, name);
        return value >= 0 ? value : null;
    }

    // pathconf(2): long pathconf(const char *path, int name); long is 64-bit on the LP64 macOS ABI, marshalled as long. The
    // value, or -1 with errno set when the query is unavailable or the name is unsupported.
    [LibraryImport("libc", EntryPoint = "pathconf", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long PathConf(string path, int name);
}
