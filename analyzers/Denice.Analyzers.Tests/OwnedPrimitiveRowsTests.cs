// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0011's owners are unchanged by the move to <see cref="OwnerRow"/>: every existing primitive family still resolves
/// to the same single owner interface behind the same assembly gate, the carve-outs still resolve to no owner, and the
/// ownerless primitives are still banned everywhere.
/// </summary>
public class OwnedPrimitiveRowsTests
{
    private const string CrossPlatform = "Denice.CrossPlatform";
    private const string Boundaries = "Denice.Boundaries";
    private const string Linux = "Denice.CrossPlatform.Linux";

    [Theory]
    [InlineData("System.IO.FileInfo", "Exists", "IFileInfo", CrossPlatform)]
    [InlineData("System.IO.DirectoryInfo", "Create", "IDirectoryInfo", CrossPlatform)]
    [InlineData("System.IO.FileSystemInfo", "Delete", "IFileSystemInfo", CrossPlatform)]
    [InlineData("System.IO.File", "ReadAllText", "IFileReader", CrossPlatform)]
    [InlineData("System.IO.Directory", "GetCurrentDirectory", "IEnvironment", CrossPlatform)]
    [InlineData("System.Environment", "GetEnvironmentVariable", "IEnvironment", CrossPlatform)]
    [InlineData("System.Reflection.Assembly", "GetEntryAssembly", "IBuildInfo", Boundaries)]
    [InlineData("System.Reflection.Assembly", "Location", "IEnvironment", CrossPlatform)]
    [InlineData("System.AppContext", "BaseDirectory", "IEnvironment", CrossPlatform)]
    [InlineData("System.Runtime.InteropServices.RuntimeInformation", "OSDescription", "IEnvironment", CrossPlatform)]
    [InlineData("System.Reflection.AssemblyName", "Version", "IBuildInfo", Boundaries)]
    [InlineData("System.Reflection.AssemblyInformationalVersionAttribute", "InformationalVersion", "IBuildInfo", Boundaries)]
    [InlineData("System.Random", "Next", "IRandomGenerator", CrossPlatform)]
    [InlineData("System.Guid", "NewGuid", "IRandomGenerator", CrossPlatform)]
    [InlineData("System.Console", "WriteLine", "IConsole", Boundaries)]
    [InlineData("System.Diagnostics.Process", "Start", "IHelperProcess", Linux)]
    [InlineData("System.IO.StreamReader", "BaseStream", "IHelperProcess", Linux)]
    public async Task EachFamily_ResolvesToItsOneOwnerRowBehindItsGate(string typeName, string memberName, string owner, string ownerAssembly)
    {
        OwnedPrimitive primitive = Assert.IsType<OwnedPrimitive>(await ResolveAsync(typeName, memberName));

        OwnerRow row = Assert.Single(primitive.Rows);
        Assert.Equal(owner, row.Name);
        Assert.Equal("Denice.Abstractions.Contracts", row.Namespace);
        Assert.False(row.LoadsPackagedLibrary);
        Assert.True(row.Gate(CSharpCompilation.Create(ownerAssembly)));
        Assert.False(row.Gate(CSharpCompilation.Create("Denice.Engine")));
        Assert.StartsWith("the class implementing " + owner, OwnedPrimitives.OwnerLabel(primitive), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.IO.File", "SetUnixFileMode")]
    [InlineData("System.Environment", "TickCount64")]
    [InlineData("System.Runtime.InteropServices.RuntimeInformation", "IsOSPlatform")]
    [InlineData("System.Guid", "Parse")]
    [InlineData("System.Reflection.Assembly", "GetTypes")]
    public async Task CarvedOutMembers_ResolveToNoOwner_TheyBelongToAnotherRule(string typeName, string memberName) =>
        Assert.Null(await ResolveAsync(typeName, memberName));

    [Theory]
    [InlineData("System.IO.FileStream", "Read")]
    [InlineData("System.IO.FileSystemWatcher", "EnableRaisingEvents")]
    [InlineData("System.IO.StreamReader", "ReadLine")]
    public async Task OwnerlessPrimitives_HaveNoRows_AndAreBannedEverywhere(string typeName, string memberName)
    {
        OwnedPrimitive primitive = Assert.IsType<OwnedPrimitive>(await ResolveAsync(typeName, memberName));

        Assert.Empty(primitive.Rows);
        Assert.Equal("no owner (grow an owned interface first)", OwnedPrimitives.OwnerLabel(primitive));
    }

    [Fact]
    public async Task ExistsSplit_KeepsItsPerTypeOwner()
    {
        OwnedPrimitive file = Assert.IsType<OwnedPrimitive>(await ResolveAsync("System.IO.File", "Exists"));
        OwnedPrimitive directory = Assert.IsType<OwnedPrimitive>(await ResolveAsync("System.IO.Directory", "Exists"));

        Assert.Equal("IFileReader", Assert.Single(file.Rows).Name);
        Assert.Equal("IDirectoryEnumerator", Assert.Single(directory.Rows).Name);
    }

    private static async Task<OwnedPrimitive?> ResolveAsync(string typeName, string memberName)
    {
        Compilation compilation = await AnalyzerRunner.CompileAsync(string.Empty).ConfigureAwait(false);
        INamedTypeSymbol type = compilation.GetTypeByMetadataName(typeName) ?? throw new InvalidOperationException(typeName + " is not in the reference assemblies");
        ISymbol member = type.GetMembers(memberName).First();
        return OwnedPrimitives.Resolve(member, type);
    }
}
