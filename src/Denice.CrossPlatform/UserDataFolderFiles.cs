// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform;

/// <summary>
/// The owned <see cref="IUserDataFolder"/>: Denice's per-user data folder, found and written only through the owned
/// file-system services. The platform says where the folder is on this OS (<see cref="IPlatformFileSystem.UserDataFolder"/>,
/// so the OS knowledge stays in the platform layer) and the base it names is read through <see cref="IEnvironment"/>.
/// A file is written whole in one step: the text goes to a temporary sibling in the same folder (named by
/// <see cref="IRandomGenerator.TemporarySiblingPath"/>), which then replaces the file; a move within one folder replaces
/// the file at once, so a reader sees the old file or the new one, never half of either. The temporary file is removed if
/// anything fails before the move. <c>settings.yaml</c> and its history, and the last update check, are written this way.
/// </summary>
internal sealed class UserDataFolderFiles : IUserDataFolder
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataFolderFiles"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal UserDataFolderFiles()
    {
    }

    /// <inheritdoc />
    public string Path
    {
        get
        {
            UserDataFolder folder = ServiceLookup.Get<IPlatformFileSystem>().UserDataFolder;
            if (folder.EnvironmentVariable is null)
            {
                return System.IO.Path.Combine(ServiceLookup.Get<IEnvironment>().GetHomeDirectory(), folder.RelativePath);
            }

            string? root = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable(folder.EnvironmentVariable);
            if (string.IsNullOrEmpty(root) || !System.IO.Path.IsPathRooted(root))
            {
                throw new InvalidOperationException(
                    $"Denice keeps its settings under the folder the environment variable {folder.EnvironmentVariable} names, but it is not set to an absolute path.");
            }

            return System.IO.Path.Combine(root, folder.RelativePath);
        }
    }

    /// <inheritdoc />
    public void WriteTextAtomically(string relativePath, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        ArgumentNullException.ThrowIfNull(text);
        string path = System.IO.Path.Combine(Path, relativePath);
        IFileWriter writer = ServiceLookup.Get<IFileWriter>();
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temporary = ServiceLookup.Get<IRandomGenerator>().TemporarySiblingPath(path);
        try
        {
            writer.WriteAllText(temporary, text);
            writer.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (ServiceLookup.Get<IFileReader>().Exists(temporary))
            {
                writer.DeleteFile(temporary);
            }
        }
    }
}
