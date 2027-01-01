// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Denice.TestHelpers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0107, a production registration is written only in Registration.cs or PlatformServices.cs: a Registrar.Shared,
/// Registrar.Each or Registrar.Add call in a production assembly's other files is reported; test and analyzer assemblies,
/// Denice.Composition, and a compilation given no categories file are not checked. A registration in a registration file
/// locates a contract the service inventory classifies for its assembly (#335): a support service, a provider of one of
/// the five required startup proof bindings, the plan's steps, each a bound step, or the one permission to start degraded,
/// for the Web Audio binding's step alone.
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
          - name: Denice.Desktop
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

    private const string DesktopAssembly = "Denice.Desktop";

    private const string StartRegistrationPath = "src/Denice.Desktop/Startup/Registration.cs";

    // Denice.Engine's real classified contracts, in the shapes of the real types: IRunClock and RunClock and PartStatus are
    // support services, IApplicationHost the web server binding's provider.
    private const string EngineTypes = """

        namespace Denice.Abstractions.Contracts
        {
            public interface IRunClock { }
        }

        namespace Denice.Engine
        {
            internal sealed class RunClock : Denice.Abstractions.Contracts.IRunClock { }

            internal sealed class PartStatus { }

            internal interface IApplicationHost { }

            internal sealed class ApplicationHost : IApplicationHost { }
        }

        namespace App
        {
            internal sealed class RunClock { }
        }
        """;

    // Denice.Desktop's start in the shapes of the real types: the plan's steps, the evidence a status step is bound to, the
    // permission to start degraded, and a step and an evidence source bound to none of the five bindings.
    private const string StartTypes = """

        namespace Denice.Desktop.Startup
        {
            internal interface IStartupStep { }

            internal interface IStatusEvidence { }

            internal sealed class StatusStep : IStartupStep
            {
                internal StatusStep(string part, IStatusEvidence source) { }
            }

            internal sealed class BrowserAudioStep : IStartupStep { }

            internal sealed class MixerOutputStep : IStartupStep { }

            internal sealed class ExtraStep : IStartupStep { }

            internal sealed class ExtraEvidence : IStatusEvidence { }

            internal sealed class StartupCoordinator
            {
                internal sealed class DegradedPermission
                {
                    internal DegradedPermission(System.Type step, string[] losses) { }
                }
            }
        }

        namespace Denice.Desktop.Browser
        {
            internal sealed class GraphicsEvidence : Denice.Desktop.Startup.IStatusEvidence { }

            internal sealed class PageEvidence : Denice.Desktop.Startup.IStatusEvidence { }

            internal sealed class ServerEvidence : Denice.Desktop.Startup.IStatusEvidence { }

            internal sealed class GraphicsProcessReporter { }
        }
        """;

    // The start's registration as Denice.Desktop.Startup.Registration writes it: a status step bound to each status part's
    // evidence, the browser audio step and its permission to start degraded, and the mixer output step.
    private const string StartRegistration = """
        foreach (string part in new[] { "webengine.graphics", "webengine.page", "webserver.application" })
        {
            Denice.Desktop.Startup.IStatusEvidence source = part switch
            {
                "webengine.graphics" => new Denice.Desktop.Browser.GraphicsEvidence(),
                "webengine.page" => new Denice.Desktop.Browser.PageEvidence(),
                _ => new Denice.Desktop.Browser.ServerEvidence(),
            };
            r.Add<Denice.Desktop.Startup.IStartupStep>(new Denice.Desktop.Startup.StatusStep(part, source));
        }

        r.Add<Denice.Desktop.Startup.IStartupStep>(new Denice.Desktop.Startup.BrowserAudioStep());
        r.Add(new Denice.Desktop.Startup.StartupCoordinator.DegradedPermission(typeof(Denice.Desktop.Startup.BrowserAudioStep), new string[0]));
        r.Add<Denice.Desktop.Startup.IStartupStep>(new Denice.Desktop.Startup.MixerOutputStep());
        r.Shared<Denice.Desktop.Browser.GraphicsProcessReporter>(_ => new Denice.Desktop.Browser.GraphicsProcessReporter());
        """;

    // Classified Denice.Engine contracts by Shared, Each and Add.
    private const string ClassifiedEngine = "r.Shared<Denice.Abstractions.Contracts.IRunClock>(_ => new Denice.Engine.RunClock()); "
        + "r.Each<Denice.Engine.PartStatus>(_ => new Denice.Engine.PartStatus()); "
        + "r.Add<Denice.Engine.RunClock>(new Denice.Engine.RunClock()); "
        + "r.Shared<Denice.Engine.IApplicationHost>(_ => new Denice.Engine.ApplicationHost());";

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
    [RenamedFrom("Denice.Analyzers.Tests.RegistrationOnlyInRegistrationFilesAnalyzerTests.ARegistrationInARegistrationFile_IsNotReported")]
    public async Task AClassifiedRegistrationInARegistrationFile_IsNotReported(string path)
    {
        Assert.Empty(await RunAsync(ClassifiedEngine, path, source: EngineTypes));
    }

    [Theory]
    [InlineData("r.Shared<IFoo>(_ => new Foo());", "src/Denice.Engine/Registration.cs")]
    [InlineData("r.Each<IFoo>(l => l.Get<IFoo>());", "src/Denice.Engine/Registration.cs")]
    [InlineData("r.Add<IFoo>(new Foo());", "src/Denice.CrossPlatform.MacOS/PlatformServices.cs")]
    [InlineData("r?.Add(new Foo());", "C:\\repo\\src\\Denice.Engine\\Registration.cs")]
    public async Task AnUnclassifiedRegistrationInARegistrationFile_IsReported(string body, string path)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, path));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.Contains("in Denice.Engine is not classified: it is in no class of the service inventory", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("r.Shared<App.RunClock>(_ => new App.RunClock());", "Denice.Engine", "App.RunClock")]
    [InlineData("r.Each<Denice.Engine.PartStatus>(_ => new Denice.Engine.PartStatus());", DesktopAssembly, "Denice.Engine.PartStatus")]
    [InlineData("r.Add<Denice.Engine.IApplicationHost>(new Denice.Engine.ApplicationHost());", DesktopAssembly, "Denice.Engine.IApplicationHost")]
    public async Task AClassifiedNameInAnotherNamespaceOrAnotherAssembly_IsReported(string body, string assembly, string located)
    {
        // A classification is the exact assembly and contract: the same simple name elsewhere, or the same contract
        // registered by another assembly, is not classified.
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, "src/Registration.cs", assembly, EngineTypes));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.StartsWith($"The registration of '{located}' in {assembly} is not classified", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStartsRegistration_WithItsFiveBindingsAndItsPermission_IsNotReported()
    {
        Assert.Empty(await RunAsync(StartRegistration, StartRegistrationPath, DesktopAssembly, StartTypes));
    }

    [Theory]
    [InlineData("r.Add<Denice.Desktop.Startup.IStartupStep>(new Denice.Desktop.Startup.ExtraStep());")]
    [InlineData("r.Shared<Denice.Desktop.Startup.IStartupStep>(_ => new Denice.Desktop.Startup.ExtraStep());")]
    [InlineData("r.Each<Denice.Desktop.Startup.IStartupStep>(l => l.Get<Denice.Desktop.Startup.IStartupStep>());")]
    public async Task AStepOfNoBinding_IsReported(string body)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, StartRegistrationPath, DesktopAssembly, StartTypes));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.Contains("which is the step of none of the five required startup proof bindings", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Denice.Desktop.Startup.MixerOutputStep")]
    [InlineData("Denice.Desktop.Startup.ExtraStep")]
    public async Task APermissionForAnyStepButBrowserAudio_IsReported(string step)
    {
        string body = $"r.Add(new Denice.Desktop.Startup.StartupCoordinator.DegradedPermission(typeof({step}), new string[0]));";
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, StartRegistrationPath, DesktopAssembly, StartTypes));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.Contains($"the permission names {step}; only Denice.Desktop.Startup.BrowserAudioStep may start degraded", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusEvidenceOfNoBinding_InARegistrationFile_IsReported()
    {
        const string body = "Denice.Desktop.Startup.IStatusEvidence source = new Denice.Desktop.Startup.ExtraEvidence(); "
            + "r.Add<Denice.Desktop.Startup.IStartupStep>(new Denice.Desktop.Startup.StatusStep(\"webengine.graphics\", source));";
        Diagnostic diagnostic = Assert.Single(await RunAsync(body, StartRegistrationPath, DesktopAssembly, StartTypes));

        diagnostic.AssertReported(RegistrationOnlyInRegistrationFilesAnalyzer.DiagnosticId);
        Assert.Contains("'Denice.Desktop.Startup.ExtraEvidence' in Denice.Desktop is not classified: it is status evidence bound to none", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnclassifiedRegistrationInATestAssemblysRegistrationFile_IsNotChecked()
    {
        Assert.Empty(await RunAsync("r.Shared<IFoo>(_ => new Foo());", "src/Denice.Tests/Registration.cs", "Denice.Tests"));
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

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string body, string path, string assembly = "Denice.Engine", string source = "") =>
        AnalyzerRunner.RunAsync<RegistrationOnlyInRegistrationFilesAnalyzer>(Source(body) + source, assembly, Categories, path);
}
