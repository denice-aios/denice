// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Changes to a project's files, keyed by file name, for a test that alters one thing in real source.
/// </summary>
internal static class ProjectFileEdits
{
    /// <summary>
    /// Replaces the one occurrence of <paramref name="find"/> in <paramref name="file"/>.
    /// </summary>
    /// <param name="files">The project's files.</param>
    /// <param name="file">The file to change.</param>
    /// <param name="find">The text to replace, which must occur exactly once, so the change is the one intended.</param>
    /// <param name="replace">The text to put in its place.</param>
    /// <returns>The same files, changed.</returns>
    internal static Dictionary<string, string> With(this Dictionary<string, string> files, string file, string find, string replace)
    {
        string text = files[file];
        int first = text.IndexOf(find, StringComparison.Ordinal);
        if (first < 0 || text.IndexOf(find, first + 1, StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException($"'{find}' does not occur exactly once in {file}, so the change would not be the one intended.");
        }

        files[file] = text.Replace(find, replace, StringComparison.Ordinal);
        return files;
    }

    /// <summary>
    /// Adds a file to the project.
    /// </summary>
    /// <param name="files">The project's files.</param>
    /// <param name="source">The new file's text.</param>
    /// <returns>The same files, with the new one.</returns>
    internal static Dictionary<string, string> AddFile(this Dictionary<string, string> files, string source)
    {
        files["Added" + files.Count + ".cs"] = source;
        return files;
    }
}
