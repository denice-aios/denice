// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers the OS-uniform services this assembly owns: the file adapters, the entry views, the environment, the
/// random source, the per-user data folder, and the callback-failure recorder.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IFileReader>(_ => new FileReaderAdapter());
        r.Shared<IDirectoryEnumerator>(_ => new DirectoryEnumeratorAdapter());
        r.Shared<IFileWriter>(_ => new FileWriterAdapter());
        r.Shared<IDirectoryWriter>(_ => new DirectoryWriterAdapter());
        r.Shared<FileInfoMaker>(_ => path => new AbstractedFileInfo(path));
        r.Shared<DirectoryInfoMaker>(_ => path => new AbstractedDirectoryInfo(path));
        r.Shared<FileSystemInfoMaker>(_ => entry => new AbstractedFileSystemInfo(entry));
        r.Shared<IEnvironment>(_ => new EnvironmentAdapter());
        r.Shared<IRandomGenerator>(_ => new RandomGeneratorAdapter());
        r.Shared<IUserDataFolder>(_ => new UserDataFolderFiles());
        r.Shared<ICallbackFailures>(_ => new CallbackFailureRecorder());
        r.Shared<IPortableFileSystem>(_ => new PortableFileSystem());
    }
}
