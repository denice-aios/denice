// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Denice.Analyzers.Tests.NativeOwnerFixture;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Owner-row resolution in the native owner table: a library maps to its one owner, an umbrella library maps by symbol
/// family, and an unknown library or an unowned symbol has no owner. The production table must keep "one owner per key".
/// </summary>
public class NativeOwnerTableTests
{
    private const string OwnerClasses = """

        namespace Fixture
        {
            public sealed class Alsa : Native.Owners.IAlsaPcm { }
            public sealed class Gst : Native.Owners.IGstMedia { }
            public sealed class Sibling { }
        }
        """;

    [Theory]
    [InlineData(AlsaLibrary, "snd_pcm_open", AlsaOwner)]
    [InlineData(AlsaLibrary, "", AlsaOwner)]
    [InlineData(LibC, "mprotect", PatcherOwner)]
    [InlineData(LibC, "getpagesize", PatcherOwner)]
    [InlineData(GstLibrary, "gst_init_check", GstOwner)]
    public void Resolve_ReturnsTheOneOwnerOfTheLibraryOrItsSymbolFamily(string library, string symbol, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(Table.Resolve(library, symbol));

        Assert.Equal(OwnersNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
    }

    [Theory]
    [InlineData(LibC, "unlink")]
    [InlineData(LibC, "")]
    [InlineData(UnownedLibrary, "anything")]
    [InlineData("LIBASOUND.SO.2", "snd_pcm_open")]
    public void Resolve_HasNoOwnerForAnUnknownLibraryOrAnUnownedSymbol(string library, string symbol) =>
        Assert.Null(Table.Resolve(library, symbol));

    [Fact]
    public void Resolve_OnlyThePackagedLibraryOwnersRowCarriesTheFlag()
    {
        Assert.True(Table.Resolve(GstLibrary, string.Empty)?.LoadsPackagedLibrary);
        Assert.False(Table.Resolve(AlsaLibrary, string.Empty)?.LoadsPackagedLibrary);
    }

    [Fact]
    public async Task OwnerQueries_ApplyTheRowsInterfaceAndAssemblyGate()
    {
        Compilation compilation = await AnalyzerRunner.CompileAsync(OwnerInterfaces + OwnerClasses, NativeAssembly);
        INamedTypeSymbol alsa = TypeOf(compilation, "Fixture.Alsa");
        INamedTypeSymbol gst = TypeOf(compilation, "Fixture.Gst");
        INamedTypeSymbol sibling = TypeOf(compilation, "Fixture.Sibling");
        Compilation elsewhere = CSharpCompilation.Create(CleanAssembly);

        Assert.True(Table.IsAnyOwner(compilation, alsa));
        Assert.False(Table.IsAnyOwner(compilation, sibling));
        Assert.False(Table.IsAnyOwner(elsewhere, alsa));
        Assert.True(Table.IsOwnerOfLibrary(compilation, alsa, AlsaLibrary));
        Assert.False(Table.IsOwnerOfLibrary(compilation, alsa, GstLibrary));
        Assert.False(Table.IsOwnerOfLibrary(elsewhere, alsa, AlsaLibrary));
        Assert.True(Table.IsPackagedLibraryLoader(compilation, gst));
        Assert.False(Table.IsPackagedLibraryLoader(compilation, alsa));
    }

    [Fact]
    public void ProductionTable_HasOneOwnerPerKey()
    {
        // Two entries for one library must both be symbol families, and the families must not share a symbol: otherwise a
        // symbol would have two owners (or a whole-library row would shadow a family).
        var clashes = NativeOwners.Table.Entries
            .SelectMany((entry, index) => NativeOwners.Table.Entries.Skip(index + 1), (first, second) => (first, second))
            .Where(pair => string.Equals(pair.first.Library, pair.second.Library, StringComparison.Ordinal)
                && (pair.first.Symbols.IsEmpty || pair.second.Symbols.IsEmpty || pair.first.Symbols.Overlaps(pair.second.Symbols)))
            .Select(pair => pair.first.Library);

        Assert.Empty(clashes);
    }

    [Fact]
    public void ProductionTable_NamesOnlyOwnersInANativeAssembly()
    {
        // No native code outside a *.Native assembly: every row's owner compiles into one of the solution's *.Native
        // assemblies and into nothing else. Each row's gate is asked of every assembly the repository's src/ holds.
        string[] assemblies = Directory.GetFiles(Path.Combine(RepositoryFiles.FindRepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .ToArray();

        Assert.All(NativeOwners.Table.Entries, entry =>
        {
            string[] admitted = assemblies.Where(name => entry.Owner.Gate(CSharpCompilation.Create(name))).ToArray();
            Assert.True(admitted.Length > 0, $"The {entry.Library} row's owner {entry.Owner.Name} compiles into no assembly of src/.");
            Assert.All(admitted, name => Assert.True(
                CrossPlatformBoundary.IsNativeAssembly(name),
                $"The {entry.Library} row's owner {entry.Owner.Name} may compile into {name}, which is not a *.Native assembly."));
        });
    }

    [Fact]
    public void ProductionResolve_ReadsTheProductionTable() =>
        Assert.All(
            NativeOwners.Table.Entries,
            entry => Assert.Equal(entry.Owner.Name, NativeOwners.Resolve(entry.Library, entry.Symbols.FirstOrDefault() ?? string.Empty)?.Name));

    private static INamedTypeSymbol TypeOf(Compilation compilation, string metadataName) =>
        compilation.GetTypeByMetadataName(metadataName) ?? throw new InvalidOperationException(metadataName + " did not compile");
}
