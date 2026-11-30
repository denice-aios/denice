// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Rule 4 of the cross-platform interop ruleset (a test, not a Roslyn analyzer): the POSIX file system is authored
/// once, in its own <c>Denice.CrossPlatform.Posix</c> assembly, and macOS and Linux both reference that assembly — it
/// is never copied and never <c>&lt;Compile Include=… Link=…&gt;</c>-shared into another project (core-layering design,
/// step 13, which replaced the earlier MacOS→Linux link-share). This fences three-per-os-libs-shared-source with the
/// assembly boundary: Windows, which writes its own file system, does not reference it.
/// </summary>
public class PosixSourceIsOneAssemblyTests
{
    private const string PosixProjectName = "Denice.CrossPlatform.Posix";

    private static readonly IReadOnlyList<string> PosixPerOsNames = new[] { "MacOS", "Linux" };

    private static readonly char[] DirectorySeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    [Fact]
    public void MacOsAndLinux_ReferenceTheSharedPosixAssembly_AndWindowsDoesNot()
    {
        string repositoryRoot = RepositoryFiles.FindRepositoryRoot();
        string posixProject = ProjectPath(repositoryRoot, PosixProjectName);
        Assert.True(File.Exists(posixProject), $"The shared POSIX project must exist: {posixProject}");

        foreach (string os in PosixPerOsNames)
        {
            string project = ProjectPath(repositoryRoot, $"Denice.CrossPlatform.{os}");
            Assert.True(
                ReferencedProjects(project).Contains(posixProject, StringComparer.OrdinalIgnoreCase),
                $"Denice.CrossPlatform.{os} must reference {PosixProjectName} for the one shared POSIX file system.");
        }

        string windowsProject = ProjectPath(repositoryRoot, "Denice.CrossPlatform.Windows");
        Assert.DoesNotContain(posixProject, ReferencedProjects(windowsProject), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoProject_LinkSharesPosixSource()
    {
        string repositoryRoot = RepositoryFiles.FindRepositoryRoot();
        string sourceRoot = Path.Combine(repositoryRoot, "src");

        foreach (string project in Directory.EnumerateFiles(sourceRoot, "*.csproj", SearchOption.AllDirectories))
        {
            string projectDirectory = Path.GetDirectoryName(project)!;
            List<string> offenders = LinkedPosixSources(projectDirectory, CompileIncludes(project));

            string message = $"{Path.GetFileName(project)} compiles POSIX source from another project: "
                + $"{string.Join(", ", offenders)}. Reference {PosixProjectName} instead of linking its files.";
            Assert.True(offenders.Count == 0, message);
        }
    }

    [Fact]
    public void LinkedPosixSources_FlagsAPlantedLinkShare()
    {
        // Planted regression: the earlier shape, the Linux project linking the MacOS POSIX source, and a link of the
        // shared assembly's own source.
        string linuxDirectory = ProjectDirectory("Denice.CrossPlatform.Linux");
        var includes = new[]
        {
            "../Denice.CrossPlatform.MacOS/Posix/PosixFileSystem.cs",
            "../Denice.CrossPlatform.Posix/IPosixVariant.cs",
            "Recording/LinuxVideoRecorder.cs",
            "../Denice.CrossPlatform.MacOS/Browser/MixerCore.cs",
        };

        List<string> offenders = LinkedPosixSources(linuxDirectory, includes);

        Assert.Equal(2, offenders.Count);
        Assert.All(offenders, offender => Assert.Contains("Posix", offender, StringComparison.Ordinal));
    }

    [Fact]
    public void LinkedPosixSources_AllowsTheProjectsOwnPosixFolder()
    {
        // A project's own Posix/ folder (where each OS keeps its IPosixVariant) is its own source, not a link-share.
        string macDirectory = ProjectDirectory("Denice.CrossPlatform.MacOS");
        var includes = new[] { "Posix/MacPosixVariant.cs" };

        Assert.Empty(LinkedPosixSources(macDirectory, includes));
    }

    private static string ProjectPath(string repositoryRoot, string name) =>
        Path.Combine(repositoryRoot, "src", name, name + ".csproj");

    private static string ProjectDirectory(string name) =>
        Path.Combine(RepositoryFiles.FindRepositoryRoot(), "src", name);

    private static IEnumerable<string> CompileIncludes(string project) =>
        RepositoryFiles.CompileIncludeElements(XDocument.Load(project)).Select(element => element.Attribute("Include")!.Value);

    private static List<string> ReferencedProjects(string project)
    {
        string projectDirectory = Path.GetDirectoryName(project)!;
        return XDocument.Load(project)
            .Descendants()
            .Where(element => string.Equals(element.Name.LocalName, "ProjectReference", StringComparison.Ordinal)
                && element.Attribute("Include") is not null)
            .Select(element => RepositoryFiles.ResolvePath(projectDirectory, element.Attribute("Include")!.Value))
            .ToList();
    }

    // The compile includes of a project that resolve outside its own directory into POSIX source: a Posix folder of
    // another project, or the shared POSIX project itself.
    private static List<string> LinkedPosixSources(string projectDirectory, IEnumerable<string> includes)
    {
        string sourceRoot = Path.GetDirectoryName(projectDirectory)!;
        string posixProjectDirectory = Path.Combine(sourceRoot, PosixProjectName);

        return includes
            .Select(include => RepositoryFiles.ResolvePath(projectDirectory, include))
            .Where(path => !RepositoryFiles.IsUnder(path, projectDirectory)
                && (RepositoryFiles.IsUnder(path, posixProjectDirectory) || IsInPosixFolder(sourceRoot, path)))
            .ToList();
    }

    // Whether path sits in a Posix folder directly inside some project under sourceRoot (src/<project>/Posix/...).
    private static bool IsInPosixFolder(string sourceRoot, string path)
    {
        string[] segments = Path.GetRelativePath(sourceRoot, path).Split(DirectorySeparators);
        return segments.Length > 2 && string.Equals(segments[1], "Posix", StringComparison.Ordinal);
    }
}
