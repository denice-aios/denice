// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IDirectoryWriter"/> adapter. It is the single class that implements the directory-write side of
/// the filesystem primitive, so it is the ONE place the raw <c>Directory</c> create/delete/set-time members are allowed
/// (DN0011 exempts exactly this owner class in this assembly). It is <c>internal</c>, made only in its assembly's
/// Register method, and handed out only as its interface.
/// </summary>
internal sealed class DirectoryWriterAdapter : IDirectoryWriter
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DirectoryWriterAdapter"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal DirectoryWriterAdapter()
    {
    }

    /// <inheritdoc />
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <inheritdoc />
    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    /// <inheritdoc />
    public void MoveDirectory(string source, string destination) => Directory.Move(source, destination);

    /// <inheritdoc />
    public void SetLastWriteTimeUtc(string path, DateTimeOffset time) =>
        Directory.SetLastWriteTimeUtc(path, time.UtcDateTime);

    /// <inheritdoc />
    // Directory.CreateTempSubdirectory is the atomic, uniquely-named directory write owned here (DN0011). Its result is
    // a raw DirectoryInfo whose FullName is owned by IFileSystemInfo, so the path is read back through the owned
    // IFileSystemInfo view (AbstractedFileSystemInfo, the one owner of that read) rather than a raw *Info member access.
    public string CreateTempSubdirectory(string prefix) =>
        ServiceLookup.Get<FileSystemInfoMaker>()(Directory.CreateTempSubdirectory(prefix)).FullName;
}
