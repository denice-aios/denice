// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The file operations that behave identically on every OS, shared by every per-OS <see cref="IPlatformFileSystem"/>
/// implementation so none of them copies the logic.
/// </summary>
public interface IPortableFileSystem
{
    /// <summary>
    /// Reads a symlink's raw, unresolved target, the same on every OS: null for a non-link (a regular file, a directory,
    /// or an absent path), and null when the entry cannot be read.
    /// </summary>
    /// <param name="linkPath">The link's path.</param>
    /// <returns>The raw target, or null.</returns>
    string? ReadLinkTarget(string linkPath);

    /// <summary>
    /// Throws when <paramref name="linkPath"/> holds a real file or directory rather than a symlink, so a re-point
    /// never replaces, and a remove never deletes, a real file or directory. The link/non-link decision is the
    /// caller's, since it is OS-divergent; the existence checks go through the owned adapters got from the lookup.
    /// </summary>
    /// <param name="linkPath">The path to inspect.</param>
    /// <param name="verb">The attempted action, named in the message (for example <c>point</c> or <c>remove</c>).</param>
    /// <param name="isLink">Whether the per-OS owner has determined the path is a symlink.</param>
    void RefuseIfRealEntry(string linkPath, string verb, bool isLink);

    /// <summary>
    /// Detects whether name matching against <paramref name="path"/> is case-sensitive, using only the owned adapters got
    /// from the lookup. This is the shared read-only fallback probe every per-OS implementation reuses when its native query
    /// is unavailable or unclear (case-sensitivity-detected-per-filesystem). It picks an existing entry in the
    /// directory whose case-flipped name is NOT itself another entry (no case-variant sibling, so no collision), then
    /// tests whether that flipped-case name resolves to an existing entry: because the flipped name is not a distinct
    /// sibling, an existing hit can only be the SAME entry, which means matching is case-insensitive. When no entry can
    /// be probed (the directory is empty, holds no letter-bearing name, or every candidate has a case-variant sibling),
    /// it returns the documented case-sensitive default.
    /// </summary>
    /// <param name="path">The directory path whose backing file system is probed.</param>
    /// <returns><see langword="true"/> when matching against <paramref name="path"/> is case-sensitive.</returns>
    bool ProbeCaseSensitive(string path);

    /// <summary>
    /// Removes the symlink at <paramref name="linkPath"/> — the link only, never its target — choosing the
    /// directory-symlink or file-symlink delete by the entry's kind, both through the owned adapters. A no-op when the
    /// path holds no symlink. This is the managed removal the Windows implementation uses; the POSIX implementation
    /// removes a link of either kind with a single delete and does not need this kind branch.
    /// </summary>
    /// <param name="linkPath">The symlink to remove.</param>
    /// <param name="isLink">Whether the per-OS owner has determined the path is a symlink.</param>
    void DeleteLinkEntry(string linkPath, bool isLink);
}
