// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// The in-memory file system a test layer fakes the file services with (<see cref="TestLayer.SimulateFileSystem"/> over
/// the real disk, <see cref="TestLayer.FakeFileSystem"/> empty), and the seams a test uses on it: a path that fails, and
/// the platform behaviors the test simulates. All five file services the layer fakes share this one overlay.
/// </summary>
public sealed class FileSystemOverlay
{
    private readonly InMemoryFileSystemStore store;

    private FileSystemOverlay(InMemoryFileSystemStore store) => this.store = store;

    /// <summary>
    /// Makes every operation on a path run a handler first: it may throw to simulate a failure.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="handler">Runs before each operation on the path.</param>
    /// <returns>This overlay.</returns>
    public FileSystemOverlay Handle(string path, PathHandler handler)
    {
        store.Handle(path, handler);
        return this;
    }

    /// <summary>
    /// Makes a path fail as the real file system does when access is denied.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>This overlay.</returns>
    public FileSystemOverlay MarkInaccessible(string path)
    {
        store.MarkInaccessible(path);
        return this;
    }

    /// <summary>
    /// Simulates whether the platform needs the executable flag set on a file it runs.
    /// </summary>
    /// <param name="needsExecutableFlag">Whether the flag is needed.</param>
    /// <returns>This overlay.</returns>
    public FileSystemOverlay SimulateExecutableFlag(bool needsExecutableFlag)
    {
        store.SetNeedsExecutableFlag(needsExecutableFlag);
        return this;
    }

    /// <summary>
    /// Simulates whether the platform's file system is case-sensitive.
    /// </summary>
    /// <param name="caseSensitive">Whether names differing only by case are different files.</param>
    /// <returns>This overlay.</returns>
    public FileSystemOverlay SimulateCaseSensitivity(bool caseSensitive)
    {
        store.SetCaseSensitive(caseSensitive);
        return this;
    }

    /// <summary>
    /// Simulates the folder the platform keeps per-user data in.
    /// </summary>
    /// <param name="userDataFolder">The folder the platform reports.</param>
    /// <returns>This overlay.</returns>
    public FileSystemOverlay SimulateUserDataFolder(UserDataFolder userDataFolder)
    {
        store.SetUserDataFolder(userDataFolder);
        return this;
    }

    /// <summary>
    /// Makes an overlay over the real file system: reads fall through to it, writes stay in memory. The temp root and the
    /// case rule are the real host's.
    /// </summary>
    /// <param name="baseReader">The real file reader.</param>
    /// <param name="baseEnumerator">The real directory enumerator.</param>
    /// <param name="basePlatform">The real platform file system.</param>
    /// <returns>The overlay.</returns>
    internal static FileSystemOverlay Over(
        IFileReader baseReader, IDirectoryEnumerator baseEnumerator, IPlatformFileSystem basePlatform) =>
        new(NewOverlay(baseReader, baseEnumerator, basePlatform, RealHost.Values.Temp, RealHost.Values.CaseSensitive));

    /// <summary>
    /// Makes an empty overlay with the real host's temp root and case rule.
    /// </summary>
    /// <returns>The overlay.</returns>
    internal static FileSystemOverlay Empty() =>
        new(NewOverlay(null, null, null, RealHost.Values.Temp, RealHost.Values.CaseSensitive));

    /// <summary>
    /// Fakes the five file services on a test layer with views of this overlay.
    /// </summary>
    /// <param name="layer">The test layer.</param>
    internal void Register(TestLayer layer) =>
        layer.Use(InMemoryFileSystem.AsFileReader(store))
            .Use(InMemoryFileSystem.AsDirectoryEnumerator(store))
            .Use(InMemoryFileSystem.AsFileWriter(store))
            .Use(InMemoryFileSystem.AsDirectoryWriter(store))
            .Use(ManagedPlatformFileSystem.Create(store));

    // The SINGLE construction site of the shared overlay (DN0027). The tempRoot and caseSensitive seed VALUES are
    // real-host-sourced by the caller, never a hardcoded literal (DN0035/DN0036).
    private static InMemoryFileSystemStore NewOverlay(
        IFileReader? baseReader,
        IDirectoryEnumerator? baseEnumerator,
        IPlatformFileSystem? basePlatform,
        string tempRoot,
        bool caseSensitive) =>
        new(baseReader, baseEnumerator, basePlatform, comparer: null, tempRoot: tempRoot, caseSensitive: caseSensitive);
}
