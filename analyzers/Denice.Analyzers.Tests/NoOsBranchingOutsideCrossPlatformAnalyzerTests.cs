// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class NoOsBranchingOutsideCrossPlatformAnalyzerTests
{
    private const string OperatingSystemBranchSource = """
        public class Sample
        {
            public bool Check() => System.OperatingSystem.IsWindows();
        }
        """;

    private const string RuntimeInformationBranchSource = """
        using System.Runtime.InteropServices;

        public class Sample
        {
            public bool Check() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        }
        """;

    private const string PlatformIfDirectiveSource = """
        public class Sample
        {
            public void Run()
            {
        #if WINDOWS
                System.Console.WriteLine("win");
        #endif
            }
        }
        """;

    // A single-OS POSITIVE branch — OperatingSystem.IsMacOS() — the inverted DN0037 rule bans inside a per-OS library.
    private const string SingleOsMacBranchSource = """
        public class Sample
        {
            public bool Check() => System.OperatingSystem.IsMacOS();
        }
        """;

    // The cross-POSIX gate a per-OS library MAY branch on: !OperatingSystem.IsWindows() partitions POSIX from Windows
    // and is live in every per-OS build, so DN0037 leaves it alone.
    private const string WindowsGateSource = """
        public class Sample
        {
            public bool Check() => !System.OperatingSystem.IsWindows();
        }
        """;

    [Fact]
    public async Task OperatingSystemIsWindows_OutsideCrossPlatformLibraries_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(OperatingSystemBranchSource, "Denice.Engine");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0009", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task RuntimeInformationIsOsPlatform_OutsideCrossPlatformLibraries_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(RuntimeInformationBranchSource, "Denice.Engine");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0009", diagnostic.Id);
    }

    [Fact]
    public async Task PlatformIfDirective_OutsideCrossPlatformLibraries_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(PlatformIfDirectiveSource, "Denice.Engine");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0009", diagnostic.Id);
    }

    [Fact]
    public async Task OperatingSystemBranch_InCrossPlatformTestsAssembly_IsReported()
    {
        // The Denice.CrossPlatform.Tests spec project is OS-agnostic and NOT one of the four platform
        // implementation libraries, so OS branching is still forbidden there — the boundary is matched exactly,
        // not by an "Denice.CrossPlatform." prefix.
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(OperatingSystemBranchSource, "Denice.CrossPlatform.Tests");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0009", diagnostic.Id);
    }

    [Fact]
    public async Task OperatingSystemBranch_InPerOsImplementationLibrary_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(OperatingSystemBranchSource, "Denice.CrossPlatform.MacOS"));
    }

    [Fact]
    public async Task PlatformIfDirective_InPerOsImplementationLibrary_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(PlatformIfDirectiveSource, "Denice.CrossPlatform.Windows"));
    }

    [Fact]
    public async Task NonPlatformIsCall_IsNotReported()
    {
        const string source = """
            public class Sample
            {
                public bool Check() => string.IsNullOrEmpty("x");
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task NonPlatformIfDirective_IsNotReported()
    {
        const string source = """
            public class Sample
            {
                public void Run()
                {
            #if DEBUG
                    System.Console.WriteLine("debug");
            #endif
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task SingleOsBranch_InPerOsImplementationLibrary_IsReportedAsAg0037()
    {
        // The inverted rule: a positive single-OS check inside a per-OS library compiles into the other OS's build as
        // permanently-dead code (the current PosixFileSystem.IsMacOS() violation).
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(SingleOsMacBranchSource, "Denice.CrossPlatform.MacOS");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0037", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task SingleOsBranch_InSharedPosixLibrary_IsReportedAsAg0037()
    {
        // The shared POSIX library compiles into both the macOS and the Linux build, so a positive single-OS check there
        // is permanently-dead code in one of them, exactly as in a per-OS library: the OS half belongs in IPosixVariant.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(SingleOsMacBranchSource, "Denice.CrossPlatform.Posix"));
        Assert.Equal("DN0037", diagnostic.Id);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Posix")]
    public async Task CrossPosixWindowsGate_InPerOsImplementationLibrary_IsNotReported(string assemblyName)
    {
        // !OperatingSystem.IsWindows() is the allowed cross-POSIX gate — live in every per-OS build, not a dead
        // single-OS branch — so neither rule fires inside a per-OS library or the shared POSIX library.
        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(WindowsGateSource, assemblyName));
    }

    [Theory]
    [InlineData("Denice.Desktop.Native")]
    [InlineData("Denice.CrossPlatform.Posix.Native")]
    public async Task OsBranching_InASharedNativeLibrary_IsReportedAsAg0009(string assemblyName)
    {
        // A shared .Native assembly compiles for more than one OS: it may declare its owner's native calls (DN0008), but
        // it keeps the cross-platform rules, so any OS branch, the cross-POSIX gate included, is DN0009's.
        foreach (string source in new[] { OperatingSystemBranchSource, SingleOsMacBranchSource, WindowsGateSource, PlatformIfDirectiveSource })
        {
            Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(source, assemblyName));
            Assert.Equal("DN0009", diagnostic.Id);
        }
    }

    [Fact]
    public async Task SingleOsBranch_InCoreCrossPlatformLibrary_IsNotReported()
    {
        // The core Denice.CrossPlatform contract library is shared, not per-OS, so it may branch freely; neither
        // DN0009 nor DN0037 constrains it.
        Assert.Empty(await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(SingleOsMacBranchSource, "Denice.CrossPlatform"));
    }

    [Fact]
    public async Task SingleOsBranch_OutsideCrossPlatformLibraries_IsReportedAsAg0009()
    {
        // The SAME OperatingSystem.IsMacOS() outside the platform libraries is the OUTWARD ban (DN0009), not DN0037 —
        // proving the two registrations are distinct and never both fire.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<NoOsBranchingOutsideCrossPlatformAnalyzer>(SingleOsMacBranchSource, "Denice.Engine"));
        Assert.Equal("DN0009", diagnostic.Id);
    }
}
