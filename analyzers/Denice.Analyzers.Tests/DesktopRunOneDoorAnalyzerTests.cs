// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class DesktopRunOneDoorAnalyzerTests
{
    private const string RuleId = DesktopRunOneDoorAnalyzer.DiagnosticId;

    private const string DesktopAssembly = "Denice.Desktop";

    private const string PerOsAssembly = "Denice.CrossPlatform.MacOS";

    // The shared desktop run with its one door (Create), another member that must not be reached, an unguarded core type,
    // and a same-named decoy in another namespace of the same assembly.
    private const string DesktopSource = """
        namespace Denice.Desktop
        {
            public sealed class DesktopRun
            {
                public static object Create(object host) => null!;

                public static object Restart() => null!;
            }

            public sealed class RecordingPipeline
            {
                public static object Create() => null!;
            }
        }

        namespace DecoyNamespace
        {
            public sealed class DesktopRun
            {
                public static object Create(object host) => null!;
            }
        }
        """;

    // The start's final transition in Denice.Desktop (#335), in the shapes of the real types: the coordinator that arms
    // and constructs boundaries, the boundary's commit, the cue hit whose mix alone commits, the frames' final animation
    // plan, the mixer's warm-up, the start's sound and its cue, and the owner that drives them, with the sound's other two
    // readers, PageLeadIn and BootShow.Create(). {{MIXINTO}} is code added to CueHit.MixInto, {{BYPASS}} code in another type.
    private const string StartupTransitionId = DesktopRunOneDoorAnalyzer.StartupTransitionDiagnosticId;

    private const string StartupSource = """
        namespace Denice.Desktop.Startup
        {
            internal interface IFinalAnimation { }

            internal sealed class StartupCoordinator
            {
                internal Boundary ArmBoundary(long at, IFinalAnimation animation) => Arm(at, animation);

                internal Boundary ArmDegradedBoundary(long at, IFinalAnimation animation) => Arm(at, animation);

                private Boundary Arm(long at, IFinalAnimation animation) => new Boundary(this, at, animation);

                internal sealed class Boundary
                {
                    internal Boundary(StartupCoordinator owner, long at, IFinalAnimation animation) { }

                    internal bool IsCommitted => false;

                    internal bool TryCommit(long start, long end) => false;
                }
            }

            internal sealed class StartupOwner
            {
                private readonly StartupCoordinator _coordinator = new StartupCoordinator();

                internal void Plan(Denice.Desktop.Frames.DesktopFrames frames, Denice.Desktop.Audio.MixerCore mixer)
                {
                    StartupCoordinator.Boundary? boundary = null;
                    object? planned = frames.PlanFinish(0, () => boundary?.IsCommitted);
                    boundary = _coordinator.ArmDegradedBoundary(1, frames.FinalAnimation(planned!));
                    boundary = _coordinator.ArmBoundary(1, frames.FinalAnimation(planned!));
                    mixer.BeginWarmUp(new Denice.Desktop.Audio.CueHit(boundary));
                    _ = frames.WithdrawFinish();
                }

                internal void Withdraw(Denice.Desktop.Frames.DesktopFrames frames) => System.Array.ForEach(new[] { 1 }, _ => frames.WithdrawFinish());

                internal double Lead => Denice.Desktop.Audio.HostSound.Inviting.LeadSeconds;

                internal Denice.Desktop.Audio.HostSound Hit()
                {
                    Denice.Desktop.Audio.HostSound sound = Denice.Desktop.Audio.HostSound.Inviting;
                    return sound.FromCue();
                }
            }

            internal sealed class PageLeadIn
            {
                private static readonly System.Lazy<double> Samples = new(() => Denice.Desktop.Audio.HostSound.Inviting.LeadSeconds);

                internal double Lead => Samples.Value;
            }
        }

        namespace Denice.Desktop.Audio
        {
            internal sealed class CueHit
            {
                private readonly Denice.Desktop.Startup.StartupCoordinator.Boundary _boundary;

                internal CueHit(Denice.Desktop.Startup.StartupCoordinator.Boundary boundary) => _boundary = boundary;

                internal void MixInto(long cycleFrame)
                {
                    _ = _boundary.TryCommit(cycleFrame, cycleFrame + 1);
                    {{MIXINTO}}
                }
            }

            internal sealed class MixerCore
            {
                internal void BeginWarmUp(CueHit hit) { }

                internal void PlaySound(HostSound sound, long atNanoseconds) { }
            }

            internal sealed class HostSound
            {
                internal static HostSound Inviting => new HostSound();

                internal double LeadSeconds => 0;

                internal HostSound FromCue() => this;
            }
        }

        namespace Denice.Desktop.Frames
        {
            internal sealed class DesktopFrames
            {
                internal object? PlanFinish(double from, System.Func<bool?> release) => null;

                internal bool WithdrawFinish() => true;

                internal Denice.Desktop.Startup.IFinalAnimation FinalAnimation(object plan) => null!;
            }

            internal sealed class BootShow
            {
                internal static BootShow Create() => Create(Denice.Desktop.Audio.HostSound.Inviting);

                internal static BootShow Create(Denice.Desktop.Audio.HostSound sound) => new BootShow();
            }
        }

        namespace Denice.Desktop.Other
        {
            internal sealed class Bypass
            {
                internal void Use(Denice.Desktop.Startup.StartupCoordinator coordinator, Denice.Desktop.Startup.StartupCoordinator.Boundary boundary,
                    Denice.Desktop.Frames.DesktopFrames frames, Denice.Desktop.Audio.MixerCore mixer, Denice.Desktop.Audio.HostSound sound)
                {
                    {{BYPASS}}
                }
            }
        }

        namespace DecoyNamespace
        {
            internal sealed class Boundary
            {
                internal bool TryCommit(long start, long end) => false;
            }
        }
        """;

    // The diagnostics run's start in Denice.Runtime (#335), in the shapes of the real types: Program.RunGui passes the THUMP
    // callback to the startup timeline's maker, from Denice.Engine. {{RUNGUI}} is code added to RunGui, {{OTHER}} code in
    // another method of Program, {{ELSEWHERE}} code in another type.
    private const string RuntimeAssemblyName = "Denice.Runtime";

    private const string EngineAssemblyName = "Denice.Engine";

    private const string EngineSource = """
        namespace Denice.Engine
        {
            public delegate object StartupTimelineMaker(long zero, System.Action<string> write, System.Action thumped);
        }
        """;

    private const string RuntimeSource = """
        namespace Denice.Runtime
        {
            internal delegate object DecoyMaker(long zero, System.Action<string> write, System.Action thumped);

            internal sealed class DiagnosticsLaunch
            {
                internal void Start() { }
            }

            internal sealed class Program
            {
                private static Denice.Engine.StartupTimelineMaker Maker => (zero, write, thumped) => new object();

                private static DecoyMaker Decoy => (zero, write, thumped) => new object();

                private static int RunGui(long started, bool script)
                {
                    DiagnosticsLaunch? diagnostics = script ? new DiagnosticsLaunch() : null;
                    object startup = Maker(started, _ => { }, () => diagnostics?.Start());
                    {{RUNGUI}}
                    return 0;
                }

                private static void Other(DiagnosticsLaunch diagnostics)
                {
                    {{OTHER}}
                }
            }

            internal sealed class Elsewhere
            {
                internal void Use(DiagnosticsLaunch diagnostics)
                {
                    {{ELSEWHERE}}
                }
            }
        }
        """;

    [Fact]
    public async Task TheDoor_FromPlatformServices_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("PlatformServices", "Denice.Desktop.DesktopRun.Create(null!)")));
    }

    [Fact]
    public async Task TheDoor_FromALambdaInPlatformServices_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("PlatformServices", "((System.Func<object>)(() => Denice.Desktop.DesktopRun.Create(null!)))()")));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Windows")]
    public async Task TheDoor_FromAnotherTypeOfAPerOsLibrary_IsReported(string assembly)
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(assembly, Composition("MacDesktopHost", "Denice.Desktop.DesktopRun.Create(null!)"));

        Diagnostic diagnostic = Assert.Single(diagnostics);
        diagnostic.AssertReported(RuleId);
        Assert.Contains("the call site is not the per-OS Denice.CrossPlatform.PlatformServices", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("is not the permitted door", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherRunMember_FromPlatformServices_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(PerOsAssembly, Composition("PlatformServices", "Denice.Desktop.DesktopRun.Restart()"));

        Diagnostic diagnostic = Assert.Single(diagnostics);
        diagnostic.AssertReported(RuleId);
        Assert.Contains("'DesktopRun.Restart' is not the permitted door", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnguardedDesktopType_FromAnyType_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("MacDesktopHost", "Denice.Desktop.RecordingPipeline.Create()")));
    }

    [Fact]
    public async Task ADecoyRunInAnotherNamespace_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("MacDesktopHost", "DecoyNamespace.DesktopRun.Create(null!)")));
    }

    [Fact]
    public async Task TheDoor_FromATypeNamedPlatformServicesInAnotherNamespace_IsReported()
    {
        const string source = """
            namespace Elsewhere
            {
                public static class PlatformServices
                {
                    public static object Build() => Denice.Desktop.DesktopRun.Create(null!);
                }
            }
            """;

        Assert.Single(await RunAsync(PerOsAssembly, source)).AssertReported(RuleId);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    public async Task AnAssemblyThatIsNotAPerOsLibrary_IsNotGated(string assembly)
    {
        Assert.Empty(await RunAsync(assembly, Composition("DesktopFixture", "Denice.Desktop.DesktopRun.Restart()")));
    }

    // A per-OS library type in the shared Denice.CrossPlatform namespace whose one method makes the given call.
    [Fact]
    public async Task TheStartsTransition_FromItsOwnSites_IsNotReported()
    {
        Assert.Empty(await RunStartupAsync(mixInto: string.Empty, bypass: string.Empty));
    }

    [Theory]
    [InlineData("_ = boundary.TryCommit(0, 1);", "Boundary.TryCommit")]
    [InlineData("_ = coordinator.ArmBoundary(0, null!);", "StartupCoordinator.ArmBoundary")]
    [InlineData("_ = coordinator.ArmDegradedBoundary(0, null!);", "StartupCoordinator.ArmDegradedBoundary")]
    [InlineData("_ = new Denice.Desktop.Audio.CueHit(boundary);", "new CueHit")]
    [InlineData("_ = new Denice.Desktop.Startup.StartupCoordinator.Boundary(coordinator, 0, null!);", "new Boundary")]
    [InlineData("_ = frames.PlanFinish(0, () => null);", "DesktopFrames.PlanFinish")]
    [InlineData("_ = frames.WithdrawFinish();", "DesktopFrames.WithdrawFinish")]
    [InlineData("_ = frames.FinalAnimation(new object());", "DesktopFrames.FinalAnimation")]
    [InlineData("mixer.BeginWarmUp(null!);", "MixerCore.BeginWarmUp")]
    public async Task TheStartsTransition_FromAnyOtherCaller_IsReported(string use, string member)
    {
        Diagnostic diagnostic = Assert.Single(await RunStartupAsync(mixInto: string.Empty, bypass: use));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("'" + member + "' is outside its site", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.Func<long, long, bool> commit = _boundary.TryCommit;", "mixInto")]
    [InlineData("System.Func<long, long, bool> commit = boundary.TryCommit;", "bypass")]
    [InlineData("System.Func<long, Denice.Desktop.Startup.IFinalAnimation, Denice.Desktop.Startup.StartupCoordinator.Boundary> arm = coordinator.ArmBoundary;", "bypass")]
    public async Task TheStartsTransition_TakenAsAMethodGroup_IsReportedEvenAtItsOwnSite(string use, string where)
    {
        Diagnostic diagnostic = Assert.Single(string.Equals(where, "mixInto", System.StringComparison.Ordinal)
            ? await RunStartupAsync(mixInto: use, bypass: string.Empty)
            : await RunStartupAsync(mixInto: string.Empty, bypass: use));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("is taken as a method group", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.Func<bool> commit = () => _boundary.TryCommit(0, 1); _ = commit();")]
    [InlineData("bool Commit() => _boundary.TryCommit(0, 1); _ = Commit();")]
    public async Task TheCommit_FromALambdaOrLocalFunctionInMixInto_IsReported(string use)
    {
        Assert.Single(await RunStartupAsync(mixInto: use, bypass: string.Empty)).AssertReported(StartupTransitionId);
    }

    [Theory]
    [InlineData("_ = Denice.Desktop.Audio.HostSound.Inviting;", "HostSound.Inviting")]
    [InlineData("_ = sound.FromCue();", "HostSound.FromCue")]
    public async Task TheStartsSound_FromAnyOtherReader_IsReported(string use, string member)
    {
        Diagnostic diagnostic = Assert.Single(await RunStartupAsync(mixInto: string.Empty, bypass: use));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("'" + member + "' is outside its site", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStartsSound_FromAnotherMemberOfBootShow_IsReported()
    {
        // BootShow.Create() alone reads the start's sound: the same read in another member of BootShow is reported.
        string source = StartupSource.Replace("internal static BootShow Create() =>", "internal static BootShow Replay() =>", System.StringComparison.Ordinal)
            .Replace("{{MIXINTO}}", string.Empty, System.StringComparison.Ordinal)
            .Replace("{{BYPASS}}", string.Empty, System.StringComparison.Ordinal);
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<DesktopRunOneDoorAnalyzer>(source, DesktopAssembly));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("'HostSound.Inviting' is outside its site", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mixer.PlaySound(sound, 0);")]
    [InlineData("mixer.PlaySound(new Denice.Desktop.Audio.HostSound(), 0); _ = sound.LeadSeconds;")]
    public async Task OtherHostSounds_PlayFromAnyCaller_AndAreNotReported(string use)
    {
        // Only the start's sound and its cue are guarded: the mixer's general sound playback stays free.
        Assert.Empty(await RunStartupAsync(mixInto: string.Empty, bypass: use));
    }

    [Fact]
    public async Task TheStartsSoundsCue_TakenAsAMethodGroup_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(await RunStartupAsync(mixInto: string.Empty, bypass: "System.Func<Denice.Desktop.Audio.HostSound> cue = sound.FromCue;"));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("is taken as a method group", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDiagnosticsStart_FromTheThumpCallbackRunGuiPassesToTheTimelineMaker_IsNotReported()
    {
        Assert.Empty(await RunRuntimeAsync(string.Empty, string.Empty, string.Empty));
    }

    [Theory]
    [InlineData("diagnostics?.Start();", "", "")]
    [InlineData("System.Action start = () => diagnostics?.Start(); start();", "", "")]
    [InlineData("_ = Decoy(started, _ => { }, () => diagnostics?.Start());", "", "")]
    [InlineData("_ = Maker(started, _ => { }, () => { System.Action start = () => diagnostics?.Start(); start(); });", "", "")]
    [InlineData("", "diagnostics.Start();", "")]
    [InlineData("", "", "diagnostics.Start();")]
    public async Task TheDiagnosticsStart_AnywhereButTheThumpCallback_IsReported(string runGui, string other, string elsewhere)
    {
        Diagnostic diagnostic = Assert.Single(await RunRuntimeAsync(runGui, other, elsewhere));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("'DiagnosticsLaunch.Start' is outside its site", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_ = Maker(started, _ => { }, diagnostics!.Start);", "")]
    [InlineData("", "System.Action start = diagnostics.Start;")]
    public async Task TheDiagnosticsStart_TakenAsAMethodGroup_IsReported(string runGui, string other)
    {
        Diagnostic diagnostic = Assert.Single(await RunRuntimeAsync(runGui, other, string.Empty));
        diagnostic.AssertReported(StartupTransitionId);
        Assert.Contains("is taken as a method group", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDiagnosticsStart_InAnotherAssembly_IsNotThisRulesBusiness()
    {
        string source = RuntimeSource.Replace("{{RUNGUI}}", string.Empty, System.StringComparison.Ordinal)
            .Replace("{{OTHER}}", string.Empty, System.StringComparison.Ordinal)
            .Replace("{{ELSEWHERE}}", "diagnostics.Start();", System.StringComparison.Ordinal);
        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<DesktopRunOneDoorAnalyzer>(source, "Denice.Runtime.Tests", EngineSource, EngineAssemblyName));
    }

    [Fact]
    public async Task ASameNamedDecoy_IsNotReported()
    {
        Assert.Empty(await RunStartupAsync(mixInto: string.Empty, bypass: "_ = new DecoyNamespace.Boundary().TryCommit(0, 1);"));
    }

    [Fact]
    public async Task TheStartsTransition_InAnotherAssembly_IsNotThisRulesBusiness()
    {
        string source = StartupSource.Replace("{{MIXINTO}}", string.Empty, System.StringComparison.Ordinal)
            .Replace("{{BYPASS}}", "_ = boundary.TryCommit(0, 1);", System.StringComparison.Ordinal);
        Assert.Empty(await AnalyzerRunner.RunAsync<DesktopRunOneDoorAnalyzer>(source, "Denice.CrossPlatform.Tests"));
    }

    private static Task<ImmutableArray<Diagnostic>> RunStartupAsync(string mixInto, string bypass) =>
        AnalyzerRunner.RunAsync<DesktopRunOneDoorAnalyzer>(
            StartupSource.Replace("{{MIXINTO}}", mixInto, System.StringComparison.Ordinal)
                .Replace("{{BYPASS}}", bypass, System.StringComparison.Ordinal),
            DesktopAssembly);

    private static Task<ImmutableArray<Diagnostic>> RunRuntimeAsync(string runGui, string other, string elsewhere) =>
        AnalyzerRunner.RunWithReferenceAsync<DesktopRunOneDoorAnalyzer>(
            RuntimeSource.Replace("{{RUNGUI}}", runGui, System.StringComparison.Ordinal)
                .Replace("{{OTHER}}", other, System.StringComparison.Ordinal)
                .Replace("{{ELSEWHERE}}", elsewhere, System.StringComparison.Ordinal),
            RuntimeAssemblyName,
            EngineSource,
            EngineAssemblyName);

    private static string Composition(string typeName, string call) => $$"""
        namespace Denice.CrossPlatform
        {
            public static class {{typeName}}
            {
                public static object Build() => {{call}};
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string assembly, string source) =>
        AnalyzerRunner.RunWithReferenceAsync<DesktopRunOneDoorAnalyzer>(source, assembly, DesktopSource, DesktopAssembly);
}
