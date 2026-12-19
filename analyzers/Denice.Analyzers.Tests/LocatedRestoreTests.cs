// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Which projects the located-types pass restores before it reads them: only those with no restore output yet, each alone
/// and with references only, so no project a real build restored is rewritten and no native payload is downloaded.
/// </summary>
public class LocatedRestoreTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "repo");

    private static readonly string Linux = Project("Denice.CrossPlatform.Linux");

    private static readonly string Windows = Project("Denice.CrossPlatform.Windows");

    private static readonly string Desktop = Project("Denice.Desktop");

    [Fact]
    public void AProjectAlreadyRestored_IsNeverRestored()
    {
        var restored = new HashSet<string>(StringComparer.Ordinal) { LocatedRestore.AssetsFile(Windows), LocatedRestore.AssetsFile(Desktop) };

        IReadOnlyList<string> unrestored = LocatedRestore.Unrestored([Windows, Linux, Desktop], restored.Contains);

        Assert.Equal([Linux], unrestored);
    }

    [Fact]
    public void EveryProjectWithNoRestoreOutput_IsRestored_InOrdinalOrder()
    {
        IReadOnlyList<string> unrestored = LocatedRestore.Unrestored([Windows, Linux, Desktop], _ => false);

        Assert.Equal(new[] { Windows, Linux, Desktop }.OrderBy(project => project, StringComparer.Ordinal), unrestored);
    }

    [Fact]
    public void AFullyRestoredSolution_RestoresNothing()
    {
        Assert.Empty(LocatedRestore.Unrestored([Windows, Linux, Desktop], _ => true));
    }

    [Fact]
    public void TheRestoreOutput_IsTheProjectsAssetsFile()
    {
        Assert.Equal(Path.Combine(Root, "Denice.CrossPlatform.Linux", "obj", "project.assets.json"), LocatedRestore.AssetsFile(Linux));
    }

    [Fact]
    public void TheRestore_IsOfTheProjectAlone_WithReferencesOnly()
    {
        IReadOnlyList<string> arguments = LocatedRestore.Arguments(Linux);

        Assert.Equal("restore", arguments[0]);
        Assert.Equal(Linux, arguments[1]);
        Assert.Contains("--no-dependencies", arguments);
        Assert.Contains("-p:DeniceRestoreReferencesOnly=true", arguments);
    }

    private static string Project(string name) => Path.Combine(Root, name, name + ".csproj");
}
