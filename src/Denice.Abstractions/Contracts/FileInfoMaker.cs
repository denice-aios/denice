// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Makes the <see cref="IFileInfo"/> view of one path. Registered in the lookup, so code calls
/// <c>ServiceLookup.Get&lt;FileInfoMaker&gt;()(path)</c> where it needs a file entry and a test swaps what it makes.
/// </summary>
/// <param name="path">The file's path.</param>
/// <returns>The file entry's view.</returns>
public delegate IFileInfo FileInfoMaker(string path);
