// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The kernel's system files (<c>/proc</c>, <c>/sys</c>, os-release), read through the owned file reader: the trimmed
/// text, or Unknown with the reason when the file is absent, empty or unreadable. Reading never throws.
/// </summary>
internal sealed class SystemFiles
{
    private readonly IFileReader _files;

    /// <summary>Initializes a new instance of the <see cref="SystemFiles"/> class over the owned file reader.</summary>
    /// <param name="files">The owned file reader.</param>
    internal SystemFiles(IFileReader files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    /// <summary>Reads a system file.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns>The trimmed text, or Unknown with the reason there is none.</returns>
    internal MachineFact<string> Read(string path)
    {
        try
        {
            return _files.Exists(path)
                ? MachineReads.Text(_files.ReadAllText(path), $"{path} is empty.")
                : MachineReads.Unknown<string>($"{path} is missing.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return MachineReads.Unknown<string>($"{path} could not be read: {exception.Message}");
        }
    }

    /// <summary>Reads the first system file that exists, in order.</summary>
    /// <param name="paths">The files' paths, the preferred one first.</param>
    /// <returns>The first readable file's trimmed text, or Unknown with every file's reason when none can be read.</returns>
    internal MachineFact<string> ReadFirst(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<string> reasons = [];
        foreach (string path in paths)
        {
            MachineFact<string> read = Read(path);
            if (read.State == MachineFactState.Known)
            {
                return read;
            }

            reasons.Add(read.Reason!);
        }

        return MachineReads.Unknown<string>(reasons.Count == 0 ? "No file was named." : string.Join(' ', reasons));
    }
}
