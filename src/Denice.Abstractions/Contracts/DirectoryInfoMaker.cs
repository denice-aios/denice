// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Makes the <see cref="IDirectoryInfo"/> view of one path. Registered in the lookup, so code calls
/// <c>ServiceLookup.Get&lt;DirectoryInfoMaker&gt;()(path)</c> where it needs a directory entry and a test swaps what it makes.
/// </summary>
/// <param name="path">The directory's path.</param>
/// <returns>The directory entry's view.</returns>
public delegate IDirectoryInfo DirectoryInfoMaker(string path);
