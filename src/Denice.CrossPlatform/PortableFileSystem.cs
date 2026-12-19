// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform;

/// <summary>
/// The file operations that behave identically on every OS, shared by every per-OS <see cref="IPlatformFileSystem"/>
/// implementation (<c>PosixFileSystem</c>, <c>WindowsFileSystem</c>), which get it from the lookup. It makes ZERO raw
/// boundary calls: every filesystem operation goes through the owned adapters it gets from the lookup where it uses them
/// (<see cref="IFileReader"/>, <see cref="IDirectoryEnumerator"/>). The OS-DIVERGENT primitives do NOT live here; they
/// live only in the one per-OS class (DN0101, ag0101-one-owner-per-os).
/// </summary>
internal sealed class PortableFileSystem : IPortableFileSystem
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PortableFileSystem"/> class. Made only in this assembly's
    /// <c>Registration.Register</c>.
    /// </summary>
    internal PortableFileSystem()
    {
    }

    /// <inheritdoc/>
    public void RefuseIfRealEntry(string linkPath, string verb, bool isLink)
    {
        if (!isLink && (ServiceLookup.Get<IFileReader>().Exists(linkPath) || ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(linkPath)))
        {
            throw new IOException($"Refusing to {verb} '{linkPath}': it is a real file or directory, not a symlink.");
        }
    }

    /// <inheritdoc/>
    public bool ProbeCaseSensitive(string path)
    {
        IReadOnlyList<DirectoryChild> children = ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(path);

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (DirectoryChild child in children)
        {
            names.Add(Path.GetFileName(child.FullPath));
        }

        foreach (DirectoryChild child in children)
        {
            string name = Path.GetFileName(child.FullPath);
            string flipped = FlipCase(name);

            // Usable only when flipping actually changed the name (it bears a letter) AND the flipped spelling is not
            // itself a distinct sibling — then an existing hit on the flipped name is provably the same entry.
            if (string.Equals(flipped, name, StringComparison.Ordinal) || names.Contains(flipped))
            {
                continue;
            }

            string flippedPath = Path.Combine(path, flipped);
            bool flippedExists = child.IsDirectory
                ? ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(flippedPath)
                : ServiceLookup.Get<IFileReader>().Exists(flippedPath);

            // The flipped-case name resolves to the same entry => case-insensitive; it does not resolve => the exact
            // case was required => case-sensitive.
            return !flippedExists;
        }

        // Even the probe cannot tell (no probeable entry): documented case-sensitive default.
        return true;
    }

    /// <inheritdoc/>
    public string? ReadLinkTarget(string linkPath)
    {
        try
        {
            // The *Info views come from the makers in the lookup, so this class holds no raw *Info.
            return ServiceLookup.Get<FileInfoMaker>()(linkPath).LinkTarget ?? ServiceLookup.Get<DirectoryInfoMaker>()(linkPath).LinkTarget;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public void DeleteLinkEntry(string linkPath, bool isLink)
    {
        if (!isLink)
        {
            return;
        }

        if (ServiceLookup.Get<IFileReader>().GetAttributes(linkPath).HasFlag(FileAttributes.Directory))
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(linkPath, recursive: false);
        }
        else
        {
            ServiceLookup.Get<IFileWriter>().DeleteFile(linkPath);
        }
    }

    // Toggles the case of every letter in the name. A name with no letters comes back unchanged, which the caller
    // treats as "not probeable". Pure string work, no boundary call.
    private static string FlipCase(string name)
    {
        char[] characters = name.ToCharArray();
        for (int i = 0; i < characters.Length; i++)
        {
            char character = characters[i];
            if (char.IsUpper(character))
            {
                characters[i] = char.ToLowerInvariant(character);
            }
            else if (char.IsLower(character))
            {
                characters[i] = char.ToUpperInvariant(character);
            }
        }

        return new string(characters);
    }
}
