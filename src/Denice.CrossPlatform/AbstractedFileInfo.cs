// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IFileInfo"/> view of one path: the ONE place a raw <see cref="FileInfo"/> is constructed
/// (DN0011 exempts this owner). It is made only through the registered <see cref="FileInfoMaker"/>.
/// </summary>
internal sealed class AbstractedFileInfo : AbstractedFileSystemInfo, IFileInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AbstractedFileInfo"/> class for one path.
    /// </summary>
    /// <param name="path">The file's path.</param>
    internal AbstractedFileInfo(string path)
        : base(new FileInfo(path))
    {
    }
}
