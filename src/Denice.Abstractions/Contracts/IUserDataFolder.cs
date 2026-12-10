// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Denice's per-user data folder (Windows <c>%LOCALAPPDATA%\Denice\</c>, macOS <c>~/Library/Application Support/Denice/</c>,
/// Linux <c>~/.config/denice/</c>), outside the install folder so updates never touch it: where it is, and writing a file
/// there whole in one step, so a crash never leaves half a file.
/// </summary>
public interface IUserDataFolder
{
    /// <summary>Gets the folder's absolute path. It touches no disk.</summary>
    /// <exception cref="InvalidOperationException">The folder's base cannot be resolved.</exception>
    string Path { get; }

    /// <summary>
    /// Replaces a file in the folder with <paramref name="text"/>: the text goes to a temporary sibling, which then replaces
    /// the file. Its folder is created if needed.
    /// </summary>
    /// <param name="relativePath">The file's path inside the folder.</param>
    /// <param name="text">The file's whole new text.</param>
    void WriteTextAtomically(string relativePath, string text);
}
