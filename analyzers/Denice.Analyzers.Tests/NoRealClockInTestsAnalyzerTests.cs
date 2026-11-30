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
/// DN0042: in test code, getting the real clock is a build error. A read of <c>ISystemServices.Clock</c> in a test
/// assembly is reported unless the container provably carries a fake clock (a <c>SystemServicesBuilder</c> chain with
/// <c>With(TimeProvider)</c> or from <c>Fake()</c>, traced through locals); an untraceable origin is reported too. The
/// real clock is allowed only in the named real-time fixtures: GpuHardware-tagged tests and the listed classes. Product
/// assemblies are not affected. A timed wait — a wait or block with a time limit — is the real clock too and is reported
/// on the same terms, unless its limit is infinite or zero. The container, the test builder and xUnit's trait live in a referenced assembly named
/// <c>Denice.TestHelpers</c>, as the builder does in reality, so the builder identity check (namespace AND assembly) holds.
/// </summary>
public class NoRealClockInTestsAnalyzerTests
{
    private const string Helpers = """
        namespace Denice.Abstractions.Contracts
        {
            public interface ISystemServices
            {
                System.TimeProvider Clock { get; }
            }
        }

        namespace Denice.TestHelpers
        {
            public sealed class SystemServicesBuilder
            {
                public static SystemServicesBuilder Real() => new SystemServicesBuilder();
                public static SystemServicesBuilder Fake() => new SystemServicesBuilder();
                public SystemServicesBuilder With(System.TimeProvider clock) => this;
                public SystemServicesBuilder With(string environment) => this;
                public SystemServicesBuilder SimulateFileSystem() => this;
                public Denice.Abstractions.Contracts.ISystemServices Build() => null!;
            }
        }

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
    public async Task TheRealBuildersClock_InAUnitTest_IsReported()
    {
        const string source = """
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class MixerTests
                {
                    public void Waits() { System.TimeProvider clock = SystemServicesBuilder.Real().Build().Clock; }
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        Assert.Equal("DN0042", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("SystemServicesBuilder.Real().Build().Clock", AnalyzerRunner.SpanText(source, diagnostic));
        Assert.Contains("FakeTimeProvider", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARealBuiltLocal_IsReported_ThroughOtherBuilderCalls()
    {
        const string source = """
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class InstallerTests
                {
                    public void Waits()
                    {
                        var services = SystemServicesBuilder.Real().SimulateFileSystem().With("home").Build();
                        System.TimeProvider clock = services.Clock;
                    }
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));
        Assert.Equal("services.Clock", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task AnUntraceableOrigin_IsReported_SoTheRealClockCannotBePassedOn()
    {
        // A parameter and a field: the container could be the real one, so the read is reported.
        const string source = """
            using Denice.Abstractions.Contracts;
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class HelperTests
                {
                    private readonly ISystemServices _services = SystemServicesBuilder.Fake().Build();

                    public static System.TimeProvider Of(ISystemServices services) => services.Clock;

                    public System.TimeProvider Field() => _services.Clock;
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0042", diagnostic.Id));
    }

    [Fact]
    public async Task ALocalWrittenWithTheRealContainerAfterAFakeOne_IsReported()
    {
        const string source = """
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class SwapTests
                {
                    public void Waits()
                    {
                        var services = SystemServicesBuilder.Fake().Build();
                        services = SystemServicesBuilder.Real().Build();
                        System.TimeProvider clock = services.Clock;
                    }
                }
            }
            """;

        _ = Assert.Single(await RunAsync(source));
    }

    [Fact]
    public async Task AFakeClock_IsFine_SubstitutedOrFromFake()
    {
        const string source = """
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class StandingClock : System.TimeProvider { }

                public sealed class FakeClockTests
                {
                    public void Waits()
                    {
                        var fake = new StandingClock();
                        System.TimeProvider substituted = SystemServicesBuilder.Real().With(fake).SimulateFileSystem().Build().Clock;
                        System.TimeProvider fromFake = SystemServicesBuilder.Fake().Build().Clock;
                        var services = SystemServicesBuilder.Real().With(fake).Build();
                        System.TimeProvider throughLocal = services.Clock;
                        var builder = SystemServicesBuilder.Real();
                        builder.With(fake);
                        System.TimeProvider throughBuilder = builder.Build().Clock;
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
            using Denice.TestHelpers;
            namespace Denice.CrossPlatform.Tests
            {
                public sealed class EncoderTests
                {
                    [Xunit.Trait("Category", "GpuHardware")]
                    public void MeasuresTheEncoder()
                    {
                        System.TimeProvider clock = SystemServicesBuilder.Real().Build().Clock;
                        System.Func<System.TimeProvider> later = () => SystemServicesBuilder.Real().Build().Clock;
                    }

                    [Xunit.Trait("Category", "SomethingElse")]
                    public void IsNotNamed() { System.TimeProvider clock = SystemServicesBuilder.Real().Build().Clock; }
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
            using Denice.Abstractions.Contracts;
            namespace Denice.CrossPlatform.Tests
            {
                internal static class FixtureChildProcess
                {
                    internal static long Begin(ISystemServices services) => services.Clock.GetTimestamp();

                    internal static class Nested
                    {
                        internal static long Stage(ISystemServices services) => services.Clock.GetTimestamp();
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
    public async Task AProductAssembly_IsNotAffected()
    {
        const string source = """
            using Denice.TestHelpers;
            namespace Denice.Engine
            {
                public sealed class Updater
                {
                    public System.TimeProvider Clock() => SystemServicesBuilder.Real().Build().Clock;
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
        AnalyzerRunner.RunWithReferenceAsync<NoRealClockInTestsAnalyzer>(source, assemblyName, Helpers, "Denice.TestHelpers");
}
