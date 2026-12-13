// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Runs <see cref="LocatedGenerator"/> over a compilation, as every Denice build does before its analyzers run, so a test
/// sees the compilation with the generated <c>Located.g.cs</c> added.
/// </summary>
internal static class LocatedGeneration
{
    /// <summary>
    /// Runs the generator and returns the compilation with what it generated.
    /// </summary>
    /// <param name="compilation">The compilation to run the generator over.</param>
    /// <returns>The compilation with the generated file added, when there is one.</returns>
    internal static CSharpCompilation Run(CSharpCompilation compilation)
    {
        _ = CSharpGeneratorDriver.Create(new LocatedGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out _);
        return (CSharpCompilation)updated;
    }

    /// <summary>
    /// Runs the generator and returns the text of the file it generated, or <see langword="null"/> when it generated none.
    /// </summary>
    /// <param name="compilation">The compilation to run the generator over.</param>
    /// <returns>The generated text, or <see langword="null"/>.</returns>
    internal static string? Text(CSharpCompilation compilation)
    {
        GeneratorDriverRunResult result = CSharpGeneratorDriver.Create(new LocatedGenerator()).RunGenerators(compilation).GetRunResult();
        return result.GeneratedTrees.SingleOrDefault()?.GetText().ToString();
    }
}
