// Copyright (c) Denice.ai. All rights reserved.

using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Denice.Analyzers.Tests;

/// <summary>
/// An additional file held in memory, handed to an analyzer as a build hands it a project's AdditionalFiles item.
/// </summary>
/// <param name="path">The file's path, as the build would give it.</param>
/// <param name="content">The file's text.</param>
internal sealed class InMemoryText(string path, string content) : AdditionalText
{
    /// <inheritdoc />
    public override string Path { get; } = path;

    /// <inheritdoc />
    public override SourceText GetText(CancellationToken cancellationToken = default)
    {
        return SourceText.From(content);
    }
}
