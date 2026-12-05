// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class EngineToBoundariesOneDoorAnalyzerTests
{
    private const string RuleId = EngineToBoundariesOneDoorAnalyzer.DiagnosticId;

    // The fake Denice.Boundaries assembly: the one permitted door (Registration.Register), a non-door member on the
    // door type, the three former adapter-factory doors (each still a static Create returning a service interface, and
    // none of them a door now that the registration method is), a factory that returns a service interface but was
    // never a door, and a same-named decoy door in another namespace of the same assembly. The real Register takes the
    // lookup's Registrar, which lives in a third assembly; this one-reference fixture cannot share that type with the
    // Engine compilation, and the door identity does not key on the parameter, so the fake door takes object.
    private const string BoundariesSource = """
        namespace Denice.Abstractions.Contracts
        {
            public interface IEnvironment { }
            public interface IConsole { }
            public interface IBuildInfo { }
            public interface IGuidFactory { }
        }

        namespace Denice.Boundaries
        {
            using Denice.Abstractions.Contracts;

            public static class Registration
            {
                public static void Register(object registrar) { }

                public static object Probe() => null!;
            }

            public static class EnvironmentAdapter
            {
                public static IEnvironment Create() => null!;
            }

            public static class ConsoleAdapter
            {
                public static IConsole Create() => null!;
            }

            public static class BuildInfoReader
            {
                public static IBuildInfo Create() => null!;
            }

            public static class GuidFactoryAdapter
            {
                public static IGuidFactory Create() => null!;
            }
        }

        namespace DecoyNamespace
        {
            public static class Registration
            {
                public static void Register(object registrar) { }
            }
        }
        """;

    // A second fake assembly that is NOT Denice.Boundaries but squats its namespace and the door's type name. The
    // permitted identity is matched on the declaring assembly too, so this cannot pose as a door.
    private const string DecoyAssemblySource = """
        namespace Denice.Boundaries
        {
            public static class Registration
            {
                public static void Register(object registrar) { }
            }
        }
        """;

    private const string BoundariesUsing = "using Denice.Boundaries;";

    // Engine's registration type's full identity, spelled from the one owner of the Engine assembly name.
    private const string ContainerFactoryType = SharedAnalyzerSources.EngineAssemblyName + ".Registration";

    private const string ContainerFactoryMethod = "Register";

    // The door member as a message names it, and the namespace-qualified door call a fixture makes. The call is
    // qualified because, written inside Denice.Engine, a bare Registration names Engine's own registration type.
    // Held once because the compliant test, the wrong-site tests and the wrong-assembly test all make this same call
    // and must make the same one.
    private const string DoorMember = "Registration.Register";

    private const string PermittedFactoryCall = "Denice.Boundaries." + DoorMember + "(r)";

    // An assembly that is NOT Denice.Engine. The container declaration below is compiled into it unchanged, so
    // the only thing that differs from the real composition point is the declaring assembly.
    private const string DecoyEngineAssembly = SharedAnalyzerSources.EngineAssemblyName + ".Decoy";

    // The container alone — the same shell every permitted-site fixture in this class is built on — compiled twice:
    // once as the real Engine assembly and once as the decoy.
    private static readonly string ContainerSource = SharedAnalyzerSources.EngineCompilation(
        string.Empty, SharedAnalyzerSources.InertContainerFactory, string.Empty);

    [Fact]
    public async Task PermittedFactory_FromContainerFactory_IsNotReported()
    {
        // The compliant fixture: the one permitted door, called from the one permitted site.
        Assert.Empty(await RunAsync(SharedAnalyzerSources.InsideContainerFactory(BoundariesUsing, PermittedFactoryCall)));
    }

    [Fact]
    public async Task PermittedFactory_FromAnotherContainerMethod_IsReported()
    {
        // The site is the Register METHOD, not the Registration type: another method on the same class is reported,
        // and the message names the site alone because the called member IS the door.
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideOtherContainerMethod(BoundariesUsing, PermittedFactoryCall));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            failedDoorAccusation: null,
            SharedAnalyzerSources.CallSiteFailureFragment);
    }

    [Fact]
    public async Task PermittedFactory_FromSameNamedContainerInAnotherNamespace_IsReported()
    {
        // The privileged CALLER's namespace — the leg of its identity that neither the assembly name nor the type
        // name covers. The class is named Registration, its Register is static, it is compiled into the real
        // Denice.Engine assembly, and the call it makes is the genuine permitted factory; only the namespace is
        // wrong. The caller identity is the conjunction, so the call is reported, and because the called member IS
        // the door the message names the site alone.
        string source = SharedAnalyzerSources.InsideContainerFactoryInWrongNamespace(
            BoundariesUsing, PermittedFactoryCall);

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);

        // DN0040 registers the call lens alone, so the one prohibited call is reported once, at the call itself.
        diagnostics.AssertSpans(source, PermittedFactoryCall);
        diagnostics.AssertNamesExactly(
            RuleId,
            failedDoorAccusation: null,
            SharedAnalyzerSources.CallSiteFailureFragment);
    }

    [Fact]
    public async Task PermittedFactory_FromAnotherEngineClass_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideOtherEngineClass(BoundariesUsing, PermittedFactoryCall));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            failedDoorAccusation: null,
            SharedAnalyzerSources.CallSiteFailureFragment);
    }

    [Fact]
    public async Task PermittedFactory_FromLambdaInsideContainerFactory_IsReported()
    {
        // The caller test takes the narrowest reading: a lambda nested in Register's body is its own method symbol.
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideLambdaInContainerFactory(BoundariesUsing, PermittedFactoryCall));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            failedDoorAccusation: null,
            SharedAnalyzerSources.CallSiteFailureFragment);
    }

    [Fact]
    public async Task PermittedFactory_FromLocalFunctionInsideContainerFactory_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideLocalFunctionInContainerFactory(
                BoundariesUsing, PermittedFactoryCall));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            failedDoorAccusation: null,
            SharedAnalyzerSources.CallSiteFailureFragment);
    }

    [Theory]
    [InlineData("EnvironmentAdapter")]
    [InlineData("ConsoleAdapter")]
    [InlineData("BuildInfoReader")]
    public async Task FormerAdapterFactory_FromContainerFactory_IsReported(string factoryType)
    {
        // The three former doors. The environment owner moved to Denice.CrossPlatform (approved Windows composition
        // amendment), and the console and build-info factories gave way to the one registration method, which
        // registers them inside Boundaries: none is a door now, so Engine calling one is rejected.
        string factory = factoryType + ".Create";
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideContainerFactory(BoundariesUsing, factory + "()"));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            SharedAnalyzerSources.CalledMemberAccusation(factory),
            failedSiteFragment: null);
    }

    [Fact]
    public async Task FifthFactoryReturningAServiceInterface_FromContainerFactory_IsReported()
    {
        // A return type grants nothing: GuidFactoryAdapter.Create() hands back a service interface and is still not
        // the named door, so it is rejected until the rule is changed to name it.
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideContainerFactory(BoundariesUsing, "GuidFactoryAdapter.Create()"));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            SharedAnalyzerSources.CalledMemberAccusation("GuidFactoryAdapter.Create"),
            failedSiteFragment: null);
    }

    [Fact]
    public async Task NonFactoryMemberOnAPermittedType_FromContainerFactory_IsReported()
    {
        // The identity is the static Register METHOD, not the type: another member on Registration is not a door.
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideContainerFactory(BoundariesUsing, "Denice.Boundaries.Registration.Probe()"));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            SharedAnalyzerSources.CalledMemberAccusation("Registration.Probe"),
            failedSiteFragment: null);
    }

    [Fact]
    public async Task SameNamedFactoryInAnotherNamespace_IsReported()
    {
        // Right assembly, wrong namespace: the identity conjunction rejects it.
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(
            SharedAnalyzerSources.InsideContainerFactory(string.Empty, "DecoyNamespace." + DoorMember + "(r)"));

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            SharedAnalyzerSources.CalledMemberAccusation(DoorMember),
            failedSiteFragment: null);
    }

    [Fact]
    public async Task SameNamedFactoryInAnotherAssembly_IsReported()
    {
        // Right namespace and type name, wrong declaring assembly: the identity conjunction rejects it too.
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunWithReferenceAsync<EngineToBoundariesOneDoorAnalyzer>(
                SharedAnalyzerSources.InsideContainerFactory(BoundariesUsing, PermittedFactoryCall),
                SharedAnalyzerSources.EngineAssemblyName,
                DecoyAssemblySource,
                "Denice.Boundaries.Decoy");

        Assert.Single(diagnostics);
        diagnostics.AssertNamesExactly(
            RuleId,
            SharedAnalyzerSources.CalledMemberAccusation(DoorMember),
            failedSiteFragment: null);
    }

    [Fact]
    public async Task AnyBoundariesCall_FromAnotherAssembly_IsNotReported()
    {
        // The rule gates only the Denice.Engine compilation; the same calls from another assembly are not its
        // business. The fixture makes every one of the rejected calls above and still reports nothing.
        const string everyRejectedCall = $$"""
            {{BoundariesUsing}}

            public class Elsewhere
            {
                public object Fifth() => GuidFactoryAdapter.Create();

                public object Former() => ConsoleAdapter.Create();

                public object NonFactory() => Registration.Probe();

                public void Permitted() => Registration.Register(this);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<EngineToBoundariesOneDoorAnalyzer>(
            everyRejectedCall, "Denice.CrossPlatform", BoundariesSource, "Denice.Boundaries"));
    }

    [Fact]
    public async Task ContainerFactoryIdentity_IsTheStaticRegisterInTheEngineAssembly()
    {
        // The privileged CALLER, checked on the predicate this gate is built from rather than only through the
        // rule's diagnostics: every gate above accepts a call only when this returns true for the call site's own
        // containing method, so the identity itself is worth pinning directly.
        IMethodSymbol register = await ContainerFactoryAsync(SharedAnalyzerSources.EngineAssemblyName);

        Assert.True(CompositionPoint.IsContainerFactoryMethod(register));
    }

    [Fact]
    public async Task ContainerFactoryIdentity_RejectsTheSameNamedMethodInAnotherAssembly()
    {
        // The wrong-assembly decoy for the CALLER, the counterpart of the wrong-assembly decoy for the CALLEE above.
        // The declaration is byte for byte the same, so the namespace, the type name, the method name and staticness
        // all still match and the ONLY difference is the assembly it is compiled into — and the conjunction rejects
        // it, so a same-named registration type elsewhere cannot self-grant the exemption. The identity match is the real
        // predicate; nothing here re-spells it.
        IMethodSymbol decoy = await ContainerFactoryAsync(DecoyEngineAssembly);

        Assert.Equal(ContainerFactoryType, decoy.ContainingType.ToDisplayString());
        Assert.Equal(ContainerFactoryMethod, decoy.Name);
        Assert.True(decoy.IsStatic);
        Assert.Equal(DecoyEngineAssembly, decoy.ContainingAssembly.Name);
        Assert.False(CompositionPoint.IsContainerFactoryMethod(decoy));
    }

    // Resolves the Registration type's Register method out of a compilation of ContainerSource named <paramref name="assemblyName"/>.
    private static async Task<IMethodSymbol> ContainerFactoryAsync(string assemblyName)
    {
        Compilation compilation =
            await AnalyzerRunner.CompileAsync(ContainerSource, assemblyName).ConfigureAwait(false);
        INamedTypeSymbol container = SharedAnalyzerSources.TypeIn(compilation, ContainerFactoryType);

        return Assert.IsAssignableFrom<IMethodSymbol>(
            Assert.Single(container.GetMembers(ContainerFactoryMethod)));
    }

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source)
    {
        return AnalyzerRunner.RunWithReferenceAsync<EngineToBoundariesOneDoorAnalyzer>(
            source, SharedAnalyzerSources.EngineAssemblyName, BoundariesSource, "Denice.Boundaries");
    }
}
