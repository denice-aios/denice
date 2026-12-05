// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>
/// Makes the owned <see cref="IFileSystemInfo"/> view of one entry a directory walk already read. Registered in the
/// lookup, so the view is made only in the assembly's Register method.
/// </summary>
/// <param name="entry">The entry the walk read.</param>
/// <returns>The entry's view.</returns>
internal delegate IFileSystemInfo FileSystemInfoMaker(FileSystemInfo entry);
