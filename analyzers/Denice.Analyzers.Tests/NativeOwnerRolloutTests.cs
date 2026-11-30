// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Denice.Analyzers.Tests.NativeOwnerFixture;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The per-assembly enforcement switch for the native owner table and DN0105: on for every listed assembly (the per-OS
/// libraries, their hardware assemblies and the per-OS spec test assembly, steps 4 and 10) and for every other assembly,
/// the <c>*.Native</c> owner assemblies included. Run with the production analyzers.
/// </summary>
public class NativeOwnerRolloutTests
{
    private const string NativeShapes = """
                public int Call(delegate* unmanaged<int> target) => target();
                public System.IntPtr Load() => NativeLibrary.Load("libanything.so");
        """;

    private static readonly string[] Switched =
    [
        "Denice.CrossPlatform.MacOS",
        "Denice.CrossPlatform.MacOS.Hardware",
        "Denice.CrossPlatform.Windows",
        "Denice.CrossPlatform.Windows.Hardware",
        "Denice.CrossPlatform.Linux",
        "Denice.CrossPlatform.Linux.Hardware",
        "Denice.CrossPlatform.Tests",
    ];

    [Fact]
    public void TheSwitchIsOnForEveryListedAssembly()
    {
        Assert.Equal(Switched, NativeOwnerRollout.All.Select(rollout => rollout.AssemblyName));
        Assert.All(NativeOwnerRollout.All, rollout => Assert.True(rollout.IsEnforced, rollout.AssemblyName));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Windows")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Windows.Hardware")]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.Runtime")]
    [InlineData("Denice.Tests")]
    [InlineData("Denice.CrossPlatform.Linux.Native")]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Native")]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    [InlineData("Denice.CrossPlatform.Linux.Hardware")]
    [InlineData("Denice.CrossPlatform.Posix")]
    public void IsEnforcedIn_EveryAssembly(string assemblyName) =>
        Assert.True(NativeOwnerRollout.IsEnforcedIn(CSharpCompilation.Create(assemblyName)));

    [Theory]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Tests")]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Windows")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Hardware")]
    [InlineData("Denice.CrossPlatform.Linux.Hardware")]
    public async Task Enforced_BothRulesReportTheNewShapes(string assemblyName)
    {
        string source = Subject(string.Empty, NativeShapes);

        ImmutableArray<Diagnostic> nativeUses = await AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assemblyName, allowUnsafe: true);
        ImmutableArray<Diagnostic> unsafeCode = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), source, assemblyName, allowUnsafe: true);

        Assert.Equal(2, nativeUses.Length);
        Assert.All(nativeUses, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(2, unsafeCode.Length);
        Assert.All(unsafeCode, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
    }
}
