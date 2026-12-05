// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IDirectoryInfo"/> view of one path: the ONE place a raw <see cref="DirectoryInfo"/> is
/// constructed (DN0011 exempts this owner). It is made only through the registered <see cref="DirectoryInfoMaker"/>.
/// </summary>
internal sealed class AbstractedDirectoryInfo : AbstractedFileSystemInfo, IDirectoryInfo
{
    private readonly DirectoryInfo _directory;

    /// <summary>
    /// Initializes a new instance of the <see cref="AbstractedDirectoryInfo"/> class for one path.
    /// </summary>
    /// <param name="path">The directory's path.</param>
    internal AbstractedDirectoryInfo(string path)
        : this(new DirectoryInfo(path))
    {
    }

    private AbstractedDirectoryInfo(DirectoryInfo directory)
        : base(directory) => _directory = directory;

    /// <inheritdoc />
    public IEnumerable<IFileSystemInfo> EnumerateFileSystemInfos()
    {
        // One pass over the real DirectoryInfo's children, yielded lazily as owned views over the entries that pass
        // already read: no re-stat and no second walk. The consumer materializes for fail-closed behavior.
        foreach (FileSystemInfo entry in _directory.EnumerateFileSystemInfos())
        {
            yield return ServiceLookup.Get<FileSystemInfoMaker>()(entry);
        }
    }
}
