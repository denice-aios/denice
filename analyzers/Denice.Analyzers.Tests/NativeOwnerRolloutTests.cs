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
/// The per-assembly enforcement switch for the native owner table and DN0105: off for the per-OS libraries and
/// the per-OS spec test assembly (which still hold native code and keep
/// <see cref="DesktopNativeInterop"/>), on for the macOS, Windows and Linux hardware assemblies (step 4) and for every other assembly, the
/// <c>*.Native</c> owner assemblies included. Run with the production analyzers.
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
    public void TheSwitchIsOffExactlyForThePerOsAssembliesThatStillHoldNativeCode()
    {
        Assert.Equal(Switched, NativeOwnerRollout.All.Select(rollout => rollout.AssemblyName));
        Assert.Equal(
            ["Denice.CrossPlatform.MacOS.Hardware", "Denice.CrossPlatform.Windows.Hardware", "Denice.CrossPlatform.Linux.Hardware"],
            NativeOwnerRollout.All.Where(rollout => rollout.IsEnforced).Select(rollout => rollout.AssemblyName));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS", false)]
    [InlineData("Denice.CrossPlatform.Windows.Hardware", true)]
    [InlineData("Denice.CrossPlatform.Tests", false)]
    [InlineData("Denice.CrossPlatform", true)]
    [InlineData("Denice.Engine", true)]
    [InlineData("Denice.Runtime", true)]
    [InlineData("Denice.Tests", true)]
    [InlineData("Denice.CrossPlatform.Linux.Native", true)]
    [InlineData("Denice.CrossPlatform.MacOS.Native", true)]
    [InlineData("Denice.CrossPlatform.Windows.Native", true)]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware", true)]
    [InlineData("Denice.CrossPlatform.Linux.Hardware", true)]
    [InlineData("Denice.CrossPlatform.Linux", false)]
    [InlineData("Denice.CrossPlatform.Posix", true)]
    public void IsEnforcedIn_FollowsTheAssemblysSwitch(string assemblyName, bool enforced) =>
        Assert.Equal(enforced, NativeOwnerRollout.IsEnforcedIn(CSharpCompilation.Create(assemblyName)));

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Windows.Hardware")]
    [InlineData("Denice.CrossPlatform.Tests")]
    public async Task NotEnforced_NeitherRuleReportsTheNewShapes(string assemblyName)
    {
        string source = Subject(string.Empty, NativeShapes);

        Assert.Empty(await AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assemblyName, allowUnsafe: true));
        Assert.Empty(await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), source, assemblyName, allowUnsafe: true));
    }

    [Theory]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Tests")]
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

    [Fact]
    public async Task NotEnforced_DesktopNativeInteropStillDecides()
    {
        // The legacy half is untouched where the switch is off: a Marshal use outside the filesystem owner and outside the
        // desktop areas is still DN0101, through DesktopNativeInterop.
        string source = Subject(string.Empty, "            public int Size() => Marshal.SizeOf<int>();");

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync(
            new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, "Denice.CrossPlatform.MacOS", allowUnsafe: true));

        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id);
    }
}
