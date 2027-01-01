// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class InteropOnlyInCrossPlatformLibrariesAnalyzerTests
{
    private const string DllImportSource = """
        using System.Runtime.InteropServices;

        internal static class Native
        {
            [DllImport("libc", EntryPoint = "rename")]
            internal static extern int Rename(string oldPath, string newPath);
        }
        """;

    // [LibraryImport] requires a partial method, and the runtime source generator that supplies the implementing half
    // does not run in a test compilation, so the fixture supplies it. The attributed declaration the rule matches is
    // unchanged.
    private const string LibraryImportSource = """
        using System.Runtime.InteropServices;

        internal static partial class Native
        {
            [LibraryImport("libc", EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8)]
            internal static partial int Rename(string oldPath, string newPath);

            internal static partial int Rename(string oldPath, string newPath) => 0;
        }
        """;

    [Fact]
    public async Task DllImport_OutsideCrossPlatformLibraries_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, "Denice.Engine");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0008", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task LibraryImport_OutsideCrossPlatformLibraries_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(LibraryImportSource, "Denice.Engine");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0008", diagnostic.Id);
    }

    [Fact]
    public async Task DllImport_InCrossPlatformTestsAssembly_IsReported()
    {
        // The Denice.CrossPlatform.Tests spec project is OS-agnostic and NOT one of the four platform
        // implementation libraries, so native interop is still forbidden there — the boundary is matched exactly,
        // not by an "Denice.CrossPlatform." prefix.
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, "Denice.CrossPlatform.Tests");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0008", diagnostic.Id);
    }

    [Fact]
    public async Task DllImport_InPerOsImplementationLibrary_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, "Denice.CrossPlatform.MacOS"));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Native")]
    [InlineData("Denice.CrossPlatform.Linux.Native")]
    [InlineData("Denice.CrossPlatform.Posix.Native")]
    [InlineData("Denice.Desktop.Native")]
    public async Task DllImport_InANativeOwnerLibrary_IsNotReported(string assembly)
    {
        // A native-owner assembly, per-OS (part of its OS's implementation) or shared (Posix.Native, Desktop.Native), is
        // where native code lives (CrossPlatformBoundary): DN0104 narrows the GPU and media libraries to the per-OS native
        // assembly and the native owner table confines each library to its owner, so DN0008 must accept their P/Invoke.
        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, assembly));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Hardware")]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    [InlineData("Denice.CrossPlatform.Windows.Hardware")]
    [InlineData("Denice.CrossPlatform.Linux.Hardware")]
    public async Task DllImport_InAnUnknownHardwareLikeLibrary_IsReported(string assembly)
    {
        // The set is exact: only the per-OS native-owner assemblies qualify (the hardware owners are part of them).
        Assert.Single(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, assembly));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Posix")]
    public async Task LibraryImport_InLinuxOrSharedPosixLibrary_IsNotReported(string assemblyName)
    {
        // The shared POSIX library holds the one PosixFileSystem and its libc bindings, so it is a platform library too.
        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(LibraryImportSource, assemblyName));
    }

    [Fact]
    public async Task Interop_InContractAssembly_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(DllImportSource, "Denice.CrossPlatform"));
    }

    [Fact]
    public async Task MethodWithoutInterop_IsNotReported()
    {
        const string source = """
            public class Sample
            {
                public int Add(int a, int b) => a + b;
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task SameNamedAttributeInDifferentNamespace_IsNotReported()
    {
        const string source = """
            namespace Custom
            {
                using System;

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class LibraryImportAttribute : Attribute
                {
                    public LibraryImportAttribute(string name)
                    {
                    }
                }

                public class Sample
                {
                    [LibraryImport("x")]
                    public void Go()
                    {
                    }
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task SameNamedDllImportAttributeInDifferentNamespace_IsNotReported()
    {
        // ROUND 9 (attribute-identity): a user-declared attribute named DllImport in a DIFFERENT namespace resolves to
        // Custom.DllImportAttribute, not System.Runtime.InteropServices.DllImportAttribute. Because the rule now matches
        // by RESOLVED type, it is not native interop and is NOT reported — the companion to the LibraryImport case.
        const string source = """
            namespace Custom
            {
                using System;

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class DllImportAttribute : Attribute
                {
                    public DllImportAttribute(string name)
                    {
                    }
                }

                public class Sample
                {
                    [DllImport("x")]
                    public void Go()
                    {
                    }
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task MalformedSameNamedDllImportAttribute_WithRequiredArgOmitted_IsNotReported()
    {
        // ROUND 10 (SOLID): pins the GetTypeInfo branch of AttributeIdentity.ResolveAttributeType as load-bearing.
        // Custom.DllImportAttribute in a DIFFERENT namespace declares a REQUIRED constructor parameter; applied here with
        // that argument OMITTED, GetSymbolInfo fails with OverloadResolutionFailure (no constructor symbol) while
        // GetTypeInfo STILL binds the user's Custom.DllImportAttribute type. Because the resolver recovers that type,
        // IsAnyOf reports it is not the BCL interop attribute and the P/Invoke-shaped method is NOT reported. Without the
        // GetTypeInfo branch this would fall through to the namespace-blind syntactic fallback and be misidentified as
        // [DllImport] — a false positive — so this fixture is what keeps a future reader from deleting the branch as dead.
        const string source = """
            namespace Custom
            {
                using System;

                [AttributeUsage(AttributeTargets.Method)]
                public sealed class DllImportAttribute : Attribute
                {
                    public DllImportAttribute(string name)
                    {
                    }
                }

                internal static class Native
                {
                    [DllImport]
                    internal static extern int Rename(string oldPath, string newPath);
                }
            }
            """;

        // The omitted required argument is the scenario, so the fixture is invalid ON PURPOSE; declaring CS7036 pins
        // it to exactly that failure and the analyzer's silence below remains the thing under test.
        Assert.Empty(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(
            source, "Denice.Engine", "CS7036"));
    }

    [Fact]
    public async Task UnresolvedInteropAttribute_IsReportedViaSyntacticFallback()
    {
        // ROUND 9 (attribute-identity): with no `using System.Runtime.InteropServices;` and no such type in scope, the
        // [DllImport] attribute is a genuinely UNDEFINED identifier — neither its constructor nor its type binds. This is
        // the unresolved-identifier case (a missing reference or using), distinct from a malformed usage where the type
        // still binds; the shared resolver falls back to the syntactic name, so native interop is still caught
        // fail-closed and the declaration is reported.
        const string source = """
            internal static class Native
            {
                [DllImport("libc", EntryPoint = "rename")]
                internal static extern int Rename(string oldPath, string newPath);
            }
            """;

        // The fixture is invalid ON PURPOSE — that is the scenario. Both the attribute name and its Attribute-suffixed
        // form fail to bind, so the compiler reports CS0246 twice; declaring them keeps the fixture pinned to exactly
        // that failure while the analyzer's own result below stays the thing under test.
        Diagnostic diagnostic =
            Assert.Single(await AnalyzerRunner.RunAsync<InteropOnlyInCrossPlatformLibrariesAnalyzer>(
                source, "Denice.Engine", "CS0246", "CS0246"));
        Assert.Equal("DN0008", diagnostic.Id);
    }
}
