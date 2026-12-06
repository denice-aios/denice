// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IDirectoryEnumerator"/> adapter. It is the single class that implements read-only directory
/// access, so it is the ONE place the raw <c>Directory</c> enumeration members are allowed (DN0011 exempts exactly this
/// owner class in this assembly). Its <see cref="EnumerateChildren"/> is the SINGLE directory walk: one pass over the
/// registered <see cref="DirectoryInfoMaker"/>'s view's <see cref="IDirectoryInfo.EnumerateFileSystemInfos"/>, reading
/// each child's kind and reparse flag from the entry that one pass already materialized — never a second walk and never
/// a per-child re-stat. It owns the fail-closed guarantee — the parameterless <see
/// cref="DirectoryInfo.EnumerateFileSystemInfos()"/> throws on an inaccessible directory rather than skipping it, and
/// this enumerator materializes the sequence to a list so that failure lands at the call. No enumerating member
/// guarantees any ordering (enumeration-no-order-guarantee). It is <c>internal</c>, made only in its assembly's
/// Register method, and handed out only as its interface.
/// </summary>
internal sealed class DirectoryEnumeratorAdapter : IDirectoryEnumerator
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DirectoryEnumeratorAdapter"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal DirectoryEnumeratorAdapter()
    {
    }

    /// <inheritdoc />
    public bool DirectoryExists(string path) => Directory.Exists(path);

    /// <inheritdoc />
    public IReadOnlyList<DirectoryChild> EnumerateChildren(string directoryPath)
    {
        // The ONE directory walk: a single pass over the directory's children through the registered directory maker. Each
        // child's kind and reparse flag are read from the entry that pass already materialized (FullName -> FullPath,
        // Attributes.HasFlag(Directory) -> IsDirectory, Attributes.HasFlag(ReparsePoint) -> IsReparsePoint) — no second
        // walk and no per-child re-stat. Materializing into the list here forces the lazy enumeration, so an
        // inaccessible directory throws at this call (fail-closed) rather than being silently skipped. No ordering is
        // applied (enumeration-no-order-guarantee).
        var children = new List<DirectoryChild>();

        foreach (IFileSystemInfo entry in ServiceLookup.Get<DirectoryInfoMaker>()(directoryPath).EnumerateFileSystemInfos())
        {
            FileAttributes attributes = entry.Attributes;
            children.Add(new DirectoryChild(
                entry.FullName,
                attributes.HasFlag(FileAttributes.Directory),
                attributes.HasFlag(FileAttributes.ReparsePoint)));
        }

        return children;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateFiles(string directoryPath, string pattern, EnumerationOptions options) =>
        Directory.EnumerateFiles(directoryPath, pattern, options).ToList();

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateDirectories(string directoryPath, string pattern, EnumerationOptions options) =>
        Directory.EnumerateDirectories(directoryPath, pattern, options).ToList();

    /// <inheritdoc />
    public DateTimeOffset GetLastWriteTimeUtc(string path) => new(Directory.GetLastWriteTimeUtc(path), TimeSpan.Zero);
}
