// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0107, a production registration is written only in Registration.cs or PlatformServices.cs: a Registrar.Shared,
/// Registrar.Each or Registrar.Add call in a production assembly's other files is reported; test and analyzer assemblies,
/// Denice.Composition, and a compilation given no categories file are not checked.
/// </summary>
public class RegistrationOnlyInRegistrationFilesAnalyzerTests
{
    // The binary categories file, in the shape eng/binary-categories.targets writes, naming one binary of each category.
    private const string Yaml = """
        binaries:
          - name: Denice.Engine
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
          - name: Denice.Composition
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
          - name: Denice.Tests
            type: test
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
          - name: Denice.Analyzers
            type: analyzer
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
        """;

    private static readonly ImmutableArray<AdditionalText> Categories =
        ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml));

    [Theory]
    [InlineData("r.Shared<IFoo>(_ => new Foo());", "App.IFoo")]
    [InlineData("r.Each<IFoo>(l => l.Get<IFoo>());", "App.IFoo")]
    [InlineData("r.Add<IFoo>(new Foo());", "App.IFoo")]
    [InlineData("r?.Add(new Foo());", "App.Foo")]
    public async Task ARegistrationInAnotherFileOfAProductionAssembly_IsReported(string body, string located)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, "src/Denice.Engine/Startup.cs"));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.StartsWith($"The registration of '{located}' is in 'Startup.cs'", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Denice.Engine/Registration.cs")]
    [InlineData("src/Denice.CrossPlatform.MacOS/PlatformServices.cs")]
    [InlineData("C:\\repo\\src\\Denice.Engine\\Registration.cs")]
    public async Task ARegistrationInARegistrationFile_IsNotReported(string path)
    {
        Assert.Empty(await RunAsync("r.Shared<IFoo>(_ => new Foo()); r.Add<IFoo>(new Foo());", path));
    }

    [Theory]
    [InlineData("Denice.Tests")]
    [InlineData("Denice.Analyzers")]
    [InlineData("Denice.Composition")]
    [InlineData("Not.Listed")]
    public async Task TestAnalyzerUnlistedAssembliesAndTheLookup_AreNotChecked(string assembly)
    {
        Assert.Empty(await RunAsync("r.Shared<IFoo>(_ => new Foo());", "src/Other.cs", assembly));
    }

    [Fact]
    public async Task ACompilationGivenNoCategoriesFile_IsNotChecked()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<RegistrationOnlyInRegistrationFilesAnalyzer>(
            Source("r.Shared<IFoo>(_ => new Foo());"), "Denice.Engine", ImmutableArray<AdditionalText>.Empty, "src/Denice.Engine/Startup.cs"));
    }

    [Fact]
    public async Task AMethodNamedAddOnAnotherType_IsNotARegistration()
    {
        Assert.Empty(await RunAsync("var all = new System.Collections.Generic.List<IFoo>(); all.Add(new Foo());", "src/Denice.Engine/Startup.cs"));
    }

    private static string Source(string body) => ServiceRuleSources.Registration(body);

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string body, string path, string assembly = "Denice.Engine") =>
        AnalyzerRunner.RunAsync<RegistrationOnlyInRegistrationFilesAnalyzer>(Source(body), assembly, Categories, path);
}
