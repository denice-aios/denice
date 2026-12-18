// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The kernel's system files (<see cref="ISystemFiles"/>), read through the file reader from the lookup. It is
/// <c>internal</c>, made only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed class SystemFiles : ISystemFiles
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SystemFiles"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal SystemFiles()
    {
    }

    /// <inheritdoc />
    public MachineFact<string> Read(string path)
    {
        IFileReader files = ServiceLookup.Get<IFileReader>();
        try
        {
            return files.Exists(path)
                ? MachineFact.Text(files.ReadAllText(path), $"{path} is empty.")
                : MachineFact.Unknown<string>($"{path} is missing.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return MachineFact.Unknown<string>($"{path} could not be read: {exception.Message}");
        }
    }

    /// <inheritdoc />
    public MachineFact<string> ReadFirst(params string[] paths)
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

        return MachineFact.Unknown<string>(reasons.Count == 0 ? "No file was named." : string.Join(' ', reasons));
    }
}
