// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0042: in test code, getting the real clock is a build error. Getting the clock from the service lookup in a test
/// assembly — <c>ServiceLookup.Get&lt;TimeProvider&gt;()</c> or <c>Resolver.Get&lt;TimeProvider&gt;()</c>, with
/// <c>TimeProvider</c> or any type derived from it — is reported: a test reads time from the <c>FakeTimeProvider</c> it
/// put on its layer, so it can never read the real clock by falling through to production. The real clock is allowed
/// only in the named real-time fixtures: GpuHardware-tagged tests and the listed classes. Product assemblies are not
/// affected. A timed wait — a wait or block with a time limit — is the real clock too and is reported on the same
/// terms, unless its limit is infinite or zero. The lookup and xUnit's trait live in a referenced assembly named
/// <c>Denice.Composition</c>, as the lookup does in reality, so the lookup identity check (namespace, name AND
/// assembly) holds.
/// </summary>
public class NoRealClockInTestsAnalyzerTests
{
    private const string Helpers = ServiceRuleSources.Lookup + """
        namespace Xunit
        {
            [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
            public sealed class TraitAttribute : System.Attribute
            {
                public TraitAttribute(string name, string value) { }
            }
        }
        """;

    private const string UnitTests = "Denice.CrossPlatform.Tests";

    [Fact]
    public async Task TheLookupsClock_InAUnitTest_IsReported()
    {
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class MixerTests
                {
                    public void Waits() { System.TimeProvider clock = ServiceLookup.Get<System.TimeProvider>(); }
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        diagnostic.AssertReported(NoRealClockInTestsAnalyzer.DiagnosticId);
        Assert.Equal("ServiceLookup.Get<System.TimeProvider>()", AnalyzerRunner.SpanText(source, diagnostic));
        Assert.Contains("FakeTimeProvider", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClockTypeDerivedFromTimeProvider_FromTheLookup_IsReported()
    {
        // Asking the lookup for a type derived from TimeProvider is getting the clock from the lookup just the same.
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class StandingClock : System.TimeProvider { }

                public sealed class DerivedTests
                {
                    public StandingClock Waits() => ServiceLookup.Get<StandingClock>();
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        diagnostic.AssertReported(NoRealClockInTestsAnalyzer.DiagnosticId);
        Assert.Equal("ServiceLookup.Get<StandingClock>()", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task TheClockFromAResolver_OrAMethodGroup_IsReported()
    {
        // A factory's resolver is the lookup too, and capturing Get as a method group reaches the clock just the same.
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class ResolverTests
                {
                    public System.TimeProvider FromResolver(Resolver resolver) => resolver.Get<System.TimeProvider>();

                    public System.Func<System.TimeProvider> Captured() => ServiceLookup.Get<System.TimeProvider>;
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);
        diagnostics.AssertAllReported(NoRealClockInTestsAnalyzer.DiagnosticId);
        diagnostics.AssertSpans(source, "resolver.Get<System.TimeProvider>()", "ServiceLookup.Get<System.TimeProvider>");
    }

    [Fact]
    public async Task TheClockThroughTheLocatorsInterface_IsReported()
    {
        // ServiceLookup.Get is a forward to IServiceLookup.Resolve; asking the interface itself, through
        // ServiceLookup.Instance or a held IServiceLookup, called or captured, is the same get.
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class InterfaceTests
                {
                    public System.TimeProvider ThroughInstance() => ServiceLookup.Instance.Resolve<System.TimeProvider>();

                    public System.TimeProvider Through(IServiceLookup lookup) => lookup.Resolve<System.TimeProvider>();

                    public System.Func<System.TimeProvider> Captured() => ServiceLookup.Instance.Resolve<System.TimeProvider>;
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);
        diagnostics.AssertAllReported(NoRealClockInTestsAnalyzer.DiagnosticId);
        diagnostics.AssertSpans(
            source,
            "ServiceLookup.Instance.Resolve<System.TimeProvider>()",
            "lookup.Resolve<System.TimeProvider>()",
            "ServiceLookup.Instance.Resolve<System.TimeProvider>");
    }

    [Fact]
    public async Task ADecoyLookupInterface_IsNotTheLocator()
    {
        // An interface merely named IServiceLookup outside the lookup's namespace and assembly is not the locator.
        const string source = """
            namespace Decoy
            {
                public interface IServiceLookup
                {
                    T Resolve<T>() where T : class;
                }
            }

            namespace Denice.CrossPlatform.Tests
            {
                public sealed class DecoyTests
                {
                    public System.TimeProvider Waits(Decoy.IServiceLookup lookup) => lookup.Resolve<System.TimeProvider>();
                }
            }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task AnotherService_AFakeClockInHand_AndADecoyLookup_AreFine()
    {
        // Getting any other service is not the clock; a clock the test made and holds is its own fake; and a type
        // merely named ServiceLookup outside the lookup's namespace and assembly is not the lookup.
        const string source = """
            using Denice.Composition;
            namespace Decoy
            {
                public static class ServiceLookup
                {
                    public static T Get<T>() where T : class => null!;
                }
            }

            namespace Denice.CrossPlatform.Tests
            {
                public sealed class StandingClock : System.TimeProvider { }

                public sealed class FakeClockTests
                {
                    public void Waits()
                    {
                        Resolver other = ServiceLookup.Get<Resolver>();
                        var fake = new StandingClock();
                        System.DateTimeOffset now = fake.GetUtcNow();
                        System.TimeProvider decoy = Decoy.ServiceLookup.Get<System.TimeProvider>();
                    }
                }
            }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task AGpuHardwareTest_MayReadTheRealClock_ButNoOtherCategory()
    {
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class EncoderTests
                {
                    [Xunit.Trait("Category", "GpuHardware")]
                    public void MeasuresTheEncoder()
                    {
                        System.TimeProvider clock = ServiceLookup.Get<System.TimeProvider>();
                        System.Func<System.TimeProvider> later = () => ServiceLookup.Get<System.TimeProvider>();
                    }

                    [Xunit.Trait("Category", "SomethingElse")]
                    public void IsNotNamed() { System.TimeProvider clock = ServiceLookup.Get<System.TimeProvider>(); }
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        Assert.True(diagnostic.Location.SourceSpan.Start > source.IndexOf("IsNotNamed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheFixtureChildProcess_MayReadTheRealClock_OnlyInItsOwnAssembly()
    {
        const string source = """
            using Denice.Composition;
            namespace Denice.CrossPlatform.Tests
            {
                internal static class FixtureChildProcess
                {
                    internal static long Begin() => ServiceLookup.Get<System.TimeProvider>().GetTimestamp();

                    internal static class Nested
                    {
                        internal static long Stage() => ServiceLookup.Get<System.TimeProvider>().GetTimestamp();
                    }
                }
            }
            """;

        // In the named assembly the class itself is allowed, its unnamed nested class is not.
        Diagnostic nested = Assert.Single(await RunAsync(source));
        Assert.True(nested.Location.SourceSpan.Start > source.IndexOf("class Nested", StringComparison.Ordinal));

        // The same class name in another test assembly is not the named fixture.
        Assert.Equal(2, (await RunAsync(source, "Denice.Runtime.Tests")).Length);
    }

    [Fact]
    public async Task ProductSourceLinkedIntoATestAssembly_IsNotAffected_ButTestCodeBesideItIs()
    {
        const string source = """
            using System;
            using System.Threading;
            using Denice.Composition;
            namespace Denice.CrossPlatform.Linux.Browser
            {
                public sealed class SpeechBridge
                {
                    public TimeProvider Clock() => ServiceLookup.Get<TimeProvider>();

                    public bool Waits(ManualResetEventSlim done) => done.Wait(TimeSpan.FromSeconds(30));
                }
            }
            namespace Denice.CrossPlatform.Tests.Speech
            {
                public sealed class SpeechBridgeTests
                {
                    public TimeProvider Clock() => ServiceLookup.Get<TimeProvider>();
                }
            }
            """;

        Diagnostic reported = Assert.Single(await RunAsync(source));
        Assert.Equal(16, reported.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public async Task AProductAssembly_IsNotAffected()
    {
        const string source = """
            using Denice.Composition;
            namespace Denice.Engine
            {
                public sealed class Updater
                {
                    public System.TimeProvider Clock() => ServiceLookup.Get<System.TimeProvider>();
                }
            }
            """;

        Assert.Empty(await RunAsync(source, "Denice.Engine"));
    }

    [Fact]
    public async Task ATimedWait_InAUnitTest_IsReported_ForEveryWaitWithALimit()
    {
        const string source = """
            using System;
            using System.Collections.Concurrent;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class BlockingSourceTests
                {
                    public async Task Waits(ManualResetEventSlim gate, SemaphoreSlim slots, WaitHandle handle, Task task, object sync, Thread thread, Barrier barrier, CountdownEvent countdown, BlockingCollection<int> queue, CancellationTokenSource source)
                    {
                        TimeSpan limit = TimeSpan.FromSeconds(10);
                        _ = gate.Wait(TimeSpan.FromSeconds(10));
                        _ = slots.Wait(limit);
                        _ = await slots.WaitAsync(limit);
                        _ = handle.WaitOne(limit);
                        _ = WaitHandle.WaitAll(new[] { handle }, limit);
                        _ = WaitHandle.WaitAny(new[] { handle }, limit);
                        _ = task.Wait(limit);
                        _ = Task.WaitAll(new[] { task }, limit);
                        _ = Task.WaitAny(new[] { task }, limit);
                        _ = Monitor.Wait(sync, limit);
                        _ = thread.Join(limit);
                        _ = barrier.SignalAndWait(limit);
                        _ = countdown.Wait(limit);
                        _ = queue.TryTake(out int taken, limit);
                        _ = queue.TryAdd(1, limit);
                        source.CancelAfter(limit);
                        using var bounded = new CancellationTokenSource(limit);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);
        Assert.Equal(17, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0042", diagnostic.Id));
        Assert.Contains("gate.Wait(TimeSpan.FromSeconds(10))", diagnostics.Select(diagnostic => AnalyzerRunner.SpanText(source, diagnostic)));
        Assert.Contains("new CancellationTokenSource(limit)", diagnostics.Select(diagnostic => AnalyzerRunner.SpanText(source, diagnostic)));
        Assert.All(diagnostics, diagnostic => Assert.Contains("timed wait", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATimedWait_InMilliseconds_IsReported()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class JoinTests
                {
                    public void Waits(ManualResetEventSlim gate, Thread thread, Task task, CancellationTokenSource source, int milliseconds)
                    {
                        _ = gate.Wait(5000);
                        _ = thread.Join(milliseconds);
                        _ = task.Wait(100, CancellationToken.None);
                        source.CancelAfter(1);
                        using var bounded = new CancellationTokenSource(250);
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);
        Assert.Equal(5, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0042", diagnostic.Id));
    }

    [Fact]
    public async Task AWaitWithoutALimit_AnInfiniteLimit_AZeroPoll_OrAClockDrivenSource_IsFine()
    {
        const string source = """
            using System;
            using System.Collections.Concurrent;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class UnboundedTests
                {
                    private const int Forever = Timeout.Infinite;

                    public async Task Waits(ManualResetEventSlim gate, SemaphoreSlim slots, WaitHandle handle, Task task, Thread thread, BlockingCollection<int> queue, TimeProvider clock)
                    {
                        gate.Wait();
                        gate.Wait(CancellationToken.None);
                        _ = gate.Wait(Timeout.Infinite);
                        _ = gate.Wait(Timeout.InfiniteTimeSpan);
                        _ = gate.Wait(Forever);
                        _ = gate.Wait(-1);
                        _ = gate.Wait(0);
                        _ = gate.Wait(TimeSpan.Zero);
                        await slots.WaitAsync();
                        _ = await slots.WaitAsync(Timeout.InfiniteTimeSpan);
                        _ = handle.WaitOne();
                        _ = handle.WaitOne(0);
                        task.Wait();
                        Task.WaitAll(task);
                        thread.Join();
                        _ = queue.TryTake(out int taken);
                        _ = queue.TryAdd(1);
                        using var manual = new CancellationTokenSource();
                        using var clocked = new CancellationTokenSource(TimeSpan.FromSeconds(10), clock);
                    }
                }
            }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task ATimedWait_InTheNamedFixtures_IsFine_ButNotInAnUnnamedClass()
    {
        const string source = """
            using System;
            using System.Threading;
            namespace Denice.CrossPlatform.Tests
            {
                internal static class FixtureChildProcess
                {
                    internal static bool Bounded(ManualResetEventSlim exited) => exited.Wait(TimeSpan.FromSeconds(30));
                }

                public sealed class EncoderTests
                {
                    [Xunit.Trait("Category", "GpuHardware")]
                    public bool MeasuresTheEncoder(ManualResetEventSlim done) => done.Wait(TimeSpan.FromSeconds(30));

                    public bool IsNotNamed(ManualResetEventSlim done) => done.Wait(TimeSpan.FromSeconds(30));
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        Assert.True(diagnostic.Location.SourceSpan.Start > source.IndexOf("IsNotNamed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATimedWait_InAProductAssembly_IsNotAffected()
    {
        const string source = """
            using System;
            using System.Threading;
            namespace Denice.Engine
            {
                public sealed class Updater
                {
                    public bool Waits(ManualResetEventSlim done) => done.Wait(TimeSpan.FromSeconds(30));
                }
            }
            """;

        Assert.Empty(await RunAsync(source, "Denice.Engine"));
    }

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assemblyName = UnitTests) =>
        AnalyzerRunner.RunWithReferenceAsync<NoRealClockInTestsAnalyzer>(
            source, assemblyName, Helpers, ServiceRuleSources.LookupAssembly);
}
