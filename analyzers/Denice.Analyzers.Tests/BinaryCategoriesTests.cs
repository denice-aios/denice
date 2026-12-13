// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Denice.Analyzers.Tests;

public class BinaryCategoriesTests
{
    // The exact shape eng/binary-categories.targets writes.
    private const string Yaml = """
        binaries:
          - name: Denice.Engine
            type: production
            language: dotnet
            references: [Denice.Abstractions]
            internalsVisibleTo: [Denice.Tests]
            located: [Denice.Abstractions.Contracts.IRunClock, System.TimeProvider]
            locatedImplementations: [Denice.Engine.RunClock]
          - name: denice-core
            type: production
            language: rust
            references: []
          - name: Denice.Tests
            type: test
            language: dotnet
            references: [Denice.Engine]
            located: [Denice.Tests.Composition.Parts.IDep]
            locatedImplementations: []
          - name: Denice.Analyzers
            type: analyzer
            language: dotnet
            references: []
          - name: denice_rules
            type: analyzer
            language: rust
            references: []
          - name: Unknown.Kind
            type: tool
            language: dotnet
            references: []
        """;

    [Theory]
    [InlineData("Denice.Engine", nameof(BinaryCategory.Production))]
    [InlineData("denice-core", nameof(BinaryCategory.Production))]
    [InlineData("Denice.Tests", nameof(BinaryCategory.Test))]
    [InlineData("Denice.Analyzers", nameof(BinaryCategory.Analyzer))]
    [InlineData("denice_rules", nameof(BinaryCategory.Analyzer))]
    public void CategoryOf_AListedName_IsItsCategory(string name, string expected)
    {
        Assert.Equal(Enum.Parse<BinaryCategory>(expected), BinaryCategories.Parse(Yaml).CategoryOf(name));
    }

    [Theory]
    [InlineData("Not.Listed")]
    [InlineData("denice.engine")]
    [InlineData("Unknown.Kind")]
    public void CategoryOf_AnUnlistedNameOrUnknownType_HasNoCategory(string name)
    {
        Assert.Null(BinaryCategories.Parse(Yaml).CategoryOf(name));
    }

    [Fact]
    public void CategoryOf_ACompilation_IsItsAssemblyCategory()
    {
        Assert.Equal(BinaryCategory.Test, BinaryCategories.Parse(Yaml).CategoryOf(CSharpCompilation.Create("Denice.Tests")));
    }

    [Fact]
    public void CategoryOf_ACompilationWithoutAName_HasNoCategory()
    {
        Assert.Null(BinaryCategories.Parse(Yaml).CategoryOf(CSharpCompilation.Create(assemblyName: null)));
    }

    [Fact]
    public void Read_FindsTheCategoriesFileAmongTheAdditionalFiles()
    {
        AnalyzerOptions options = Options(
            new InMemoryText("/repo/stylecop.json", "{}"),
            new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml));

        Assert.Equal(BinaryCategory.Analyzer, BinaryCategories.Read(options, CancellationToken.None).CategoryOf("Denice.Analyzers"));
    }

    [Fact]
    public void Read_WithoutTheCategoriesFile_HasNoCategories()
    {
        AnalyzerOptions options = Options(new InMemoryText("/repo/stylecop.json", "{}"));

        Assert.Null(BinaryCategories.Read(options, CancellationToken.None).CategoryOf("Denice.Engine"));
    }

    [Fact]
    public void Located_IsWhatEveryBinaryLocates_TypesAndImplementations()
    {
        Assert.Equal(
            ["Denice.Abstractions.Contracts.IRunClock", "Denice.Engine.RunClock", "Denice.Tests.Composition.Parts.IDep", "System.TimeProvider"],
            BinaryCategories.Parse(Yaml).Located.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Denice.Abstractions.Contracts.ISettings")]
    [InlineData("Denice.Abstractions.Contracts.IRunClock")]
    [InlineData("Denice.Abstractions.Contracts.IStatus")]
    [InlineData("System.TimeProvider")]
    [InlineData("Denice.Engine.RunClock")]
    public void TheBuildsOwnFile_ListsWhatTheSolutionLocates(string name)
    {
        // The located-types pass wrote these into the file before this test project compiled (eng/binary-categories.targets).
        string file = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "obj", BinaryCategories.FileName);

        Assert.Contains(name, BinaryCategories.Parse(File.ReadAllText(file)).Located);
    }

    [Fact]
    public void Parse_WindowsLineEndings_ReadsTheSameCategories()
    {
        Assert.Equal(BinaryCategory.Production, BinaryCategories.Parse(Yaml.Replace("\n", "\r\n", StringComparison.Ordinal)).CategoryOf("Denice.Engine"));
    }

    [Theory]
    [InlineData("Denice.Runtime", nameof(BinaryCategory.Production))]
    [InlineData("Denice.CrossPlatform.Windows.Native", nameof(BinaryCategory.Production))]
    [InlineData("denice-entry", nameof(BinaryCategory.Production))]
    [InlineData("Denice.Analyzers.Tests", nameof(BinaryCategory.Test))]
    [InlineData("Denice.Analyzers", nameof(BinaryCategory.Analyzer))]
    [InlineData("denice_rules", nameof(BinaryCategory.Analyzer))]
    public void TheBuildsOwnFile_CategorizesTheRepository(string name, string expected)
    {
        // The build wrote this file before compiling this test project (eng/binary-categories.targets).
        string file = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "obj", BinaryCategories.FileName);

        Assert.Equal(Enum.Parse<BinaryCategory>(expected), BinaryCategories.Parse(File.ReadAllText(file)).CategoryOf(name));
    }

    [Theory]
    [InlineData("Denice.Runtime", "dotnet")]
    [InlineData("Denice.Analyzers", "dotnet")]
    [InlineData("denice-entry", "rust")]
    [InlineData("denice_rules", "rust")]
    public void TheBuildsOwnFile_GivesEachBinaryItsLanguage(string name, string expected)
    {
        // Each entry is name, type, language, references, in that order (eng/binary-categories.targets).
        string file = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "obj", BinaryCategories.FileName);
        string[] lines = File.ReadAllLines(file);
        int at = Array.IndexOf(lines, "  - name: " + name);

        Assert.True(at >= 0, name + " is in the file");
        Assert.Equal("    language: " + expected, lines[at + 2]);
    }

    [Theory]
    [InlineData("Denice.Updates", "[Denice.ReleaseCheck, Denice.Tests]")]
    [InlineData("Denice.Yaml", "[]")]
    [InlineData("denice-core", "[]")]
    public void TheBuildsOwnFile_ListsEachBinarysInternalsVisibleToGrants(string name, string expected)
    {
        // Each entry is name, type, language, references, internalsVisibleTo, in that order (eng/binary-categories.targets).
        string file = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "obj", BinaryCategories.FileName);
        string[] lines = File.ReadAllLines(file);
        int at = Array.IndexOf(lines, "  - name: " + name);

        Assert.True(at >= 0, name + " is in the file");
        Assert.Equal("    internalsVisibleTo: " + expected, lines[at + 4]);
    }

    private static AnalyzerOptions Options(params AdditionalText[] files)
    {
        return new AnalyzerOptions(ImmutableArray.Create(files));
    }
}
