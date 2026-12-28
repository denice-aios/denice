// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0111, what the lookup is asked for is registered on every OS the code runs on: a ServiceLookup.Get, ServiceLookup.All,
/// IServiceLookup.Resolve, IServiceLookup.ResolveAll, Resolver.Get or Resolver.All in a production assembly whose type no
/// production binary registered on one of the assembly's OSes locates is reported, naming the OSes it is missing on. A
/// binary registers on an OS only when that OS's composition root reaches its Register; a type parameter is checked where
/// its generic method is called with a concrete type. A type located on every OS, test and analyzer assemblies,
/// Denice.Composition, and a compilation given no categories file are not reported.
/// </summary>
public class LookupRegisteredOnEveryOsAnalyzerTests
{
    // The binary categories file, in the shape eng/binary-categories.targets writes: Denice.Desktop runs on every OS, is
    // each OS's composition root (startsOn), registers each OS's per-OS binary, and locates App.IFoo; each per-OS binary
    // runs on its own OS and locates App.IBar only on two of them. Denice.Unreached ships on every OS and locates App.IQux,
    // but no Register reaches it. Denice.Tests registers App.IBaz, which no production OS has.
    private const string Yaml = """
        binaries:
          - name: Denice.Desktop
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: [App.IFoo]
            locatedImplementations: [App.Foo]
            runsOn: [linux-x64, osx-arm64, win-x64]
            registers: [linux-x64:Denice.CrossPlatform.Linux, osx-arm64:Denice.CrossPlatform.MacOS, win-x64:Denice.CrossPlatform.Windows]
            startsOn: [linux-x64, osx-arm64, win-x64]
          - name: Denice.CrossPlatform.MacOS
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: [App.IBar]
            locatedImplementations: []
            runsOn: [osx-arm64]
          - name: Denice.CrossPlatform.Windows
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: [App.IBar]
            locatedImplementations: []
            runsOn: [win-x64]
          - name: Denice.CrossPlatform.Linux
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
            runsOn: [linux-x64]
          - name: Denice.Unreached
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: [App.IQux]
            locatedImplementations: []
            runsOn: [linux-x64, osx-arm64, win-x64]
          - name: Denice.Composition
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
            runsOn: [linux-x64, osx-arm64, win-x64]
          - name: Denice.Tests
            type: test
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: [App.IBaz]
            locatedImplementations: []
            runsOn: []
          - name: Denice.Analyzers
            type: analyzer
            language: dotnet
            references: []
            internalsVisibleTo: []
            located: []
            locatedImplementations: []
            runsOn: []
        """;

    private const string Types = """
        namespace App
        {
            public interface IBar { }

            public interface IBaz { }

            public interface IQux { }

            internal sealed class Other
            {
                internal T Get<T>() where T : class => null!;
            }

            internal static class Uses
            {
                internal static void Use()
                {
                    BODY
                }

                internal static T Generic<T>() where T : class => Denice.Composition.ServiceLookup.Get<T>();

                internal static T Outer<T>() where T : class => Generic<T>();
            }

            internal sealed class Holder<T>
                where T : class
            {
                internal T Value => Denice.Composition.ServiceLookup.Get<T>();
            }

            internal sealed class Wrapper<TWrapped>
                where TWrapped : class
            {
                internal TWrapped Value => new Holder<TWrapped>().Value;
            }
        }

        """;

    // The lookup's assembly with a public generic method of another assembly that asks the lookup for its type parameter.
    private const string RemoteForwarder = ServiceRuleSources.Lookup + """
        namespace Remote
        {
            public static class Forward
            {
                public static T Get<T>() where T : class => Denice.Composition.ServiceLookup.Get<T>();
            }
        }
        """;

    private static readonly ImmutableArray<AdditionalText> Categories =
        ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml));

    [Theory]
    [InlineData("_ = Denice.Composition.ServiceLookup.Get<IBar>();", "Denice.Composition.ServiceLookup.Get<IBar>()", "App.IBar", "linux-x64")]
    [InlineData("_ = Denice.Composition.ServiceLookup.All<IBar>();", "Denice.Composition.ServiceLookup.All<IBar>()", "App.IBar", "linux-x64")]
    [InlineData("_ = Denice.Composition.ServiceLookup.Get<IBaz>();", "Denice.Composition.ServiceLookup.Get<IBaz>()", "App.IBaz", "linux-x64, osx-arm64, win-x64")]
    [InlineData("System.Func<IBar> later = Denice.Composition.ServiceLookup.Get<IBar>;", "Denice.Composition.ServiceLookup.Get<IBar>", "App.IBar", "linux-x64")]
    [InlineData("_ = Denice.Composition.ServiceLookup.Instance.Resolve<IBar>();", "Denice.Composition.ServiceLookup.Instance.Resolve<IBar>()", "App.IBar", "linux-x64")]
    [InlineData("_ = Denice.Composition.ServiceLookup.Instance.ResolveAll<IBaz>();", "Denice.Composition.ServiceLookup.Instance.ResolveAll<IBaz>()", "App.IBaz", "linux-x64, osx-arm64, win-x64")]
    public async Task ATypeMissingOnAnOsTheAssemblyRunsOn_IsReportedWithTheOses(string body, string call, string asked, string missing)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, "Denice.Desktop"));

        diagnostic.AssertReported(LookupRegisteredOnEveryOsAnalyzer.DiagnosticId);
        Assert.Equal(
            $"'{call}' asks the lookup for '{asked}', which no registration locates on {missing}; Denice.Desktop ships on linux-x64, osx-arm64, win-x64",
            diagnostic.Message());
    }

    [Fact]
    public async Task AResolverLookupInARegistrationFactory_IsChecked()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("Denice.Composition.Registrar r = null!; r.Shared<IFoo>(l => (IFoo)l.Get<IBar>());", "Denice.Desktop"));

        Assert.Contains("'App.IBar', which no registration locates on linux-x64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResolverAllInARegistrationFactory_IsChecked()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("Denice.Composition.Registrar r = null!; r.Shared<IFoo>(l => (IFoo)l.All<IBaz>());", "Denice.Desktop"));

        Assert.Contains("'App.IBaz', which no registration locates on linux-x64, osx-arm64, win-x64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Windows")]
    public async Task ATypeLocatedOnTheOnlyOsTheAssemblyRunsOn_IsNotReported(string assembly)
    {
        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBar>();", assembly));
    }

    [Fact]
    public async Task ATypeLocatedOnEveryOs_IsNotReported()
    {
        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IFoo>(); _ = Denice.Composition.ServiceLookup.All<IFoo>();", "Denice.Desktop"));
    }

    [Fact]
    public async Task ATypeLocatedOnEveryOs_AskedThroughTheLocatorsResolveOrResolveAll_IsNotReported()
    {
        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Instance.Resolve<IFoo>(); _ = Denice.Composition.ServiceLookup.Instance.ResolveAll<IFoo>();", "Denice.Desktop"));
    }

    [Fact]
    public async Task ATypeLocatedOnlyByATestBinary_IsReportedOnEveryOs()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBaz>();", "Denice.CrossPlatform.Linux"));

        Assert.EndsWith("which no registration locates on linux-x64; Denice.CrossPlatform.Linux ships on linux-x64", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOsWhoseRegistrationsWereNotAllRead_IsStillChecked_AndTheReportNamesWhatWasNotRead()
    {
        // Denice.CrossPlatform.Linux's registrations could not all be read (a build that restored only some projects). A
        // type registered by what was read passes; one that is not is still reported on linux-x64, naming the binary.
        string partial = Yaml.Replace("runsOn: [linux-x64]", "runsOn: [linux-x64]\n    locatedComplete: false", StringComparison.Ordinal);
        Assert.NotEqual(Yaml, partial);
        ImmutableArray<AdditionalText> categories = ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, partial));

        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IFoo>();", "Denice.Desktop", categories));
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBar>();", "Denice.Desktop", categories));
        Assert.Contains(
            "which no registration locates on linux-x64 (the build could not read every registration of Denice.CrossPlatform.Linux);",
            diagnostic.Message(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALookupOfATypeParameter_IsCheckedWhereItsMethodIsCalledWithAConcreteType()
    {
        Assert.Empty(await RunAsync("_ = Generic<IFoo>();", "Denice.Desktop"));
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Generic<IBar>();", "Denice.Desktop"));

        Assert.Equal(
            "'Uses.Generic<App.IBar>' asks the lookup for 'App.IBar', which no registration locates on linux-x64; Denice.Desktop ships on linux-x64, osx-arm64, win-x64",
            diagnostic.Message());
    }

    [Fact]
    public async Task ATypeParameterPassedOnThroughAnotherGenericMethod_IsCheckedAtTheOutermostConcreteCall()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Outer<IBar>();", "Denice.Desktop"));

        Assert.StartsWith("'Uses.Outer<App.IBar>' asks the lookup for 'App.IBar', which no registration locates on linux-x64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALookupOfAClassTypeParameter_IsCheckedOnceWhereTheClassIsConstructedWithAConcreteType()
    {
        Assert.Empty(await RunAsync("_ = new Holder<IFoo>().Value;", "Denice.Desktop"));
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = new Holder<IBar>().Value;", "Denice.Desktop"));

        Assert.StartsWith("'Holder<IBar>.new' asks the lookup for 'App.IBar', which no registration locates on linux-x64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClassTypeParameterPassedOnToAnotherGenericClass_IsCheckedAtTheOutermostConcreteType()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = new Wrapper<IBar>().Value;", "Denice.Desktop"));

        Assert.StartsWith("'Wrapper<IBar>.new' asks the lookup for 'App.IBar',", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherAssemblysGenericMethod_IsCheckedWhereItIsCalled_WhenTheCategoriesFileSaysItForwards()
    {
        // The method's body is in the referenced assembly, which this compilation sees only as metadata; the located-types
        // pass, which reads every project, writes that its type parameter reaches the lookup.
        const string Remote = "M:Remote.Forward.Get``1~``0#0";
        string forwarding = Yaml.Replace("    runsOn: [osx-arm64]", "    runsOn: [osx-arm64]\n    forwards: [" + Remote + "]", StringComparison.Ordinal);
        Assert.NotEqual(Yaml, forwarding);
        ImmutableArray<AdditionalText> categories = ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, forwarding));

        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Remote.Forward.Get<IBar>();", "Denice.Desktop", categories, RemoteForwarder));
        Assert.StartsWith("'Forward.Get<App.IBar>' asks the lookup for 'App.IBar', which no registration locates on linux-x64;", diagnostic.Message(), StringComparison.Ordinal);
        Assert.Empty(await RunAsync("_ = Remote.Forward.Get<IBar>();", "Denice.Desktop", Categories, RemoteForwarder));
    }

    [Fact]
    public async Task AGenericLookupMethodNeverCalledWithAConcreteType_ReportsNothing()
    {
        Assert.Empty(await RunAsync("_ = Generic<IFoo>(); _ = Outer<IFoo>();", "Denice.Desktop"));
    }

    [Fact]
    public async Task ATypeLocatedOnlyByABinaryWhoseRegisterNothingReaches_IsReportedOnEveryOs()
    {
        // Denice.Unreached ships on every OS and locates App.IQux, but no composition root's Register calls reach its
        // Register, so on no OS is App.IQux registered.
        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IQux>();", "Denice.Desktop"));

        Assert.Contains("'App.IQux', which no registration locates on linux-x64, osx-arm64, win-x64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShippedBinaryTheRootDoesNotRegisterOnItsOs_RegistersNothingThere()
    {
        // Denice.CrossPlatform.MacOS still ships on osx-arm64 and locates App.IBar, but the root no longer calls its
        // Register there: shipping is not being registered.
        string unregistered = Yaml.Replace("osx-arm64:Denice.CrossPlatform.MacOS, ", string.Empty, StringComparison.Ordinal);
        Assert.NotEqual(Yaml, unregistered);
        ImmutableArray<AdditionalText> categories = ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, unregistered));

        Diagnostic diagnostic = Assert.Single(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBar>();", "Denice.Desktop", categories));

        Assert.Contains("which no registration locates on linux-x64, osx-arm64;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Denice.Tests")]
    [InlineData("Denice.Analyzers")]
    [InlineData("Denice.Composition")]
    [InlineData("Not.Listed")]
    public async Task TestAnalyzerUnlistedAssembliesAndTheLookup_AreNotChecked(string assembly)
    {
        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBaz>();", assembly));
    }

    [Fact]
    public async Task AProductionAssemblyThatShipsOnNoOs_IsNotChecked()
    {
        ImmutableArray<AdditionalText> categories = ServiceRuleSources.Locating("Denice.Desktop", "App.IFoo", string.Empty);

        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBaz>();", "Denice.Desktop", categories));
    }

    [Fact]
    public async Task ACompilationGivenNoCategoriesFile_IsNotChecked()
    {
        Assert.Empty(await RunAsync("_ = Denice.Composition.ServiceLookup.Get<IBaz>();", "Denice.Desktop", ImmutableArray<AdditionalText>.Empty));
    }

    [Fact]
    public async Task AMethodNamedGetOnAnotherType_IsNotALookup()
    {
        Assert.Empty(await RunAsync("_ = new Other().Get<IBaz>();", "Denice.Desktop"));
    }

    // The fixture types and the uses, compiled into the assembly under analysis, against the lookup compiled into its own
    // assembly, as the real lookup is recognised.
    private static Task<ImmutableArray<Diagnostic>> RunAsync(string body, string assembly, ImmutableArray<AdditionalText>? categories = null, string reference = ServiceRuleSources.Lookup) =>
        AnalyzerRunner.RunWithReferenceAsync<LookupRegisteredOnEveryOsAnalyzer>(
            ServiceRuleSources.Types + Types.Replace("BODY", body, StringComparison.Ordinal),
            assembly,
            reference,
            ServiceRuleSources.LookupAssembly,
            categories ?? Categories);
}
