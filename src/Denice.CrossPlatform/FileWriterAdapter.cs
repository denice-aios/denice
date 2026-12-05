// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IFileWriter"/> adapter. It is the single class that implements the file-write side of the
/// filesystem primitive, so it is the ONE place the raw <c>System.IO.File</c> write/copy/move/delete members are
/// allowed (DN0011 exempts exactly this owner class in this assembly). Directory-mutating operations are <see
/// cref="IDirectoryWriter"/>'s, not this owner's. It is <c>internal</c>, made only in its assembly's Register method,
/// and handed out only as its interface.
/// </summary>
internal sealed class FileWriterAdapter : IFileWriter
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FileWriterAdapter"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal FileWriterAdapter()
    {
    }

    /// <inheritdoc />
    public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
        File.WriteAllBytesAsync(path, bytes, ct);

    /// <inheritdoc />
    public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);

    /// <inheritdoc />
    public void Copy(string source, string destination, bool overwrite = false) =>
        File.Copy(source, destination, overwrite);

    /// <inheritdoc />
    public void Move(string source, string destination, bool overwrite = false) =>
        File.Move(source, destination, overwrite);

    /// <inheritdoc />
    public void DeleteFile(string path) => File.Delete(path);
}
