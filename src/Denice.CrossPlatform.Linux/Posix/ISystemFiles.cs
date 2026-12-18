// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The kernel's system files (<c>/proc</c>, <c>/sys</c>, os-release): the trimmed text, or Unknown with the reason when the
/// file is absent, empty or unreadable. Reading never throws.
/// </summary>
internal interface ISystemFiles
{
    /// <summary>Reads a system file.</summary>
    /// <param name="path">The file's path.</param>
    /// <returns>The trimmed text, or Unknown with the reason there is none.</returns>
    MachineFact<string> Read(string path);

    /// <summary>Reads the first system file that exists, in order.</summary>
    /// <param name="paths">The files' paths, the preferred one first.</param>
    /// <returns>The first readable file's trimmed text, or Unknown with every file's reason when none can be read.</returns>
    MachineFact<string> ReadFirst(params string[] paths);
}
