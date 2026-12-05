// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IFileSystemInfo"/> view over one entry. It is the one reader of the raw
/// <see cref="FileSystemInfo"/> members (DN0011) and never re-stats the entry. The file and directory views derive from
/// it, so the <c>FullName</c>/<c>Attributes</c>/<c>LinkTarget</c> block is written once.
/// </summary>
internal class AbstractedFileSystemInfo : IFileSystemInfo
{
    private readonly FileSystemInfo _entry;

    /// <summary>
    /// Initializes a new instance of the <see cref="AbstractedFileSystemInfo"/> class over one entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    internal AbstractedFileSystemInfo(FileSystemInfo entry) => _entry = entry;

    /// <inheritdoc />
    public string FullName => _entry.FullName;

    /// <inheritdoc />
    public FileAttributes Attributes => _entry.Attributes;

    /// <inheritdoc />
    public string? LinkTarget => _entry.LinkTarget;
}
