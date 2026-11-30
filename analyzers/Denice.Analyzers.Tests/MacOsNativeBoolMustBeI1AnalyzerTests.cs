// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0103: in the macOS implementation library, every bool return and parameter of a P/Invoke must be marshalled as
/// UnmanagedType.I1 (the one-byte Darwin bool). Scoped to the macOS assembly; the Windows 4-byte BOOL is correct there.
/// </summary>
public class MacOsNativeBoolMustBeI1AnalyzerTests
{
    private const string BoolReturnSource = """
        using System.Runtime.InteropServices;
        internal static class Native
        {
            [DllImport("libSystem")]
            internal static extern bool Evaluate();
        }
        """;

    [Fact]
    public async Task BoolReturnWithoutMarshalAs_InMacOs_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(BoolReturnSource, "Denice.CrossPlatform.MacOS"));
        Assert.Equal("DN0103", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    public async Task BoolReturnWithoutMarshalAs_InTheMacOsHardwareAndNativeAssemblies_IsReported(string assembly)
    {
        // The macOS hardware and native-owner assemblies call the same Darwin ABI, so their native bools are one byte too.
        Assert.Equal("DN0103", Assert.Single(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(BoolReturnSource, assembly)).Id);
    }

    [Fact]
    public async Task BoolReturnWithoutMarshalAs_InTheWindowsHardwareAssembly_IsNotReported() =>
        Assert.Empty(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(BoolReturnSource, "Denice.CrossPlatform.Windows.Hardware"));

    [Fact]
    public async Task BoolParameterWithoutMarshalAs_InMacOs_IsReported()
    {
        const string source = """
            using System.Runtime.InteropServices;
            internal static class Native
            {
                [DllImport("libSystem")]
                internal static extern int Evaluate(bool interactive);
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(source, "Denice.CrossPlatform.MacOS"));
        Assert.Equal("DN0103", diagnostic.Id);
    }

    [Fact]
    public async Task BoolReturnMarshalledAsI1_InMacOs_IsNotReported()
    {
        const string source = """
            using System.Runtime.InteropServices;
            internal static class Native
            {
                [DllImport("libSystem")]
                [return: MarshalAs(UnmanagedType.I1)]
                internal static extern bool Evaluate();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(source, "Denice.CrossPlatform.MacOS"));
    }

    [Fact]
    public async Task BoolReturnWithoutMarshalAs_InWindows_IsNotReported()
    {
        // Scoped to the macOS assembly: the Windows 4-byte UnmanagedType.Bool is correct, so this rule does not fire
        // in the Windows library.
        Assert.Empty(await AnalyzerRunner.RunAsync<MacOsNativeBoolMustBeI1Analyzer>(BoolReturnSource, "Denice.CrossPlatform.Windows"));
    }
}
