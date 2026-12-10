// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The per-user data folder a test layer that fails what it does not fake gives the code under test, when that code
/// reaches the folder (the settings.yaml provider, the browser's cache path): a folder at
/// <see cref="TestLookup.UserDataFolderName"/> under the real home folder that exists only in the layer's in-memory file
/// system, so nothing reads or writes the real Denice folder. A file is written whole through the layer's file services.
/// </summary>
public sealed class FakeUserDataFolder : IUserDataFolder
{
    private FakeUserDataFolder()
    {
    }

    /// <inheritdoc />
    public string Path => System.IO.Path.Combine(RealHost.Values.Home, TestLookup.UserDataFolderName);

    /// <summary>
    /// Fakes the per-user data folder on a test layer, with an empty file system held in memory for it
    /// (<see cref="TestLayer.FakeFileSystem"/>): the folder holds no settings.yaml, so every setting the test does not
    /// name reads what ships.
    /// </summary>
    /// <param name="layer">The test layer.</param>
    /// <returns>The layer, to fake the next service.</returns>
    public static TestLayer Use(TestLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        _ = layer.FakeFileSystem();
        return layer.Use<IUserDataFolder>(new FakeUserDataFolder());
    }

    /// <inheritdoc />
    public void WriteTextAtomically(string relativePath, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        ArgumentNullException.ThrowIfNull(text);
        string path = System.IO.Path.Combine(Path, relativePath);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        ServiceLookup.Get<IFileWriter>().WriteAllText(path, text);
    }
}
