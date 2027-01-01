// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test's files for the orb's figures: the bytes of each file by its name, whatever folder it is read from, so a test
/// gives the orb a logo's coin file or an image's point file without touching the disk. Only reading bytes is served.
/// </summary>
public sealed class FigureFiles : IFileReader
{
    private readonly Dictionary<string, byte[]> _files;
    private readonly Dictionary<string, int>? _reads;

    private FigureFiles(Dictionary<string, byte[]> files, Dictionary<string, int>? reads)
    {
        _files = files;
        _reads = reads;
    }

    /// <inheritdoc />
    public bool Exists(string path) => _files.ContainsKey(Path.GetFileName(path));

    /// <inheritdoc />
    public byte[] ReadAllBytes(string path)
    {
        string name = Path.GetFileName(path);
        if (_reads is not null)
        {
            lock (_reads)
            {
                _reads[name] = _reads.GetValueOrDefault(name) + 1;
            }
        }

        return _files.TryGetValue(name, out byte[]? bytes) ? bytes : throw new FileNotFoundException($"No test file {path}.", path);
    }

    /// <inheritdoc />
    public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct) => Task.FromResult(ReadAllBytes(path));

    /// <inheritdoc />
    public string ReadAllText(string path) => throw new NotSupportedException("The orb's figures read bytes.");

    /// <inheritdoc />
    public Task<string> ReadAllTextAsync(string path, CancellationToken ct) => throw new NotSupportedException("The orb's figures read bytes.");

    /// <inheritdoc />
    public FileAttributes GetAttributes(string path) => throw new NotSupportedException("The orb's figures read bytes.");

    /// <inheritdoc />
    public DateTimeOffset GetLastWriteTimeUtc(string path) => throw new NotSupportedException("The orb's figures read bytes.");

    /// <summary>Creates the files, each its name and bytes.</summary>
    /// <param name="files">The files.</param>
    /// <returns>The reader.</returns>
    internal static IFileReader Of(params (string Name, byte[] Bytes)[] files) => new FigureFiles(Named(files), reads: null);

    /// <summary>Creates the files, each its name and bytes, counting each read of a file by its name.</summary>
    /// <param name="reads">Where each file's reads are counted, by its name.</param>
    /// <param name="files">The files.</param>
    /// <returns>The reader.</returns>
    internal static IFileReader Counting(Dictionary<string, int> reads, params (string Name, byte[] Bytes)[] files) => new FigureFiles(Named(files), reads);

    private static Dictionary<string, byte[]> Named((string Name, byte[] Bytes)[] files)
    {
        var named = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach ((string name, byte[] bytes) in files)
        {
            named[name] = bytes;
        }

        return named;
    }
}
