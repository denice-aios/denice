// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class TimeMustUseTimeProviderAnalyzerTests
{
    private const string UtcNowSource = """
        using System;

        public class Sample
        {
            public DateTime When() => DateTime.UtcNow;
        }
        """;

    // Engine's registration method registering the clock: Denice.Engine's Registration.Register handing the lookup
    // TimeProvider.System. ONE source run under two different assembly names — the real Engine, where it is the
    // construction site and is accepted, and a same-named decoy assembly, where it is not — so the two tests differ
    // only in that argument. Same technique as UtcNowSource above, which the two DateTime.UtcNow tests share the same
    // way.
    private const string RegistrationInEngineSource = $$"""
        {{ServiceRuleSources.Lookup}}
        namespace Denice.Engine
        {
            internal static class Registration
            {
                internal static void Register(Denice.Composition.Registrar r) => r.Shared<System.TimeProvider>(_ => System.TimeProvider.System);
            }
        }
        """;

    [Fact]
    public async Task DateTimeUtcNow_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(UtcNowSource, "Denice.Engine"));
        Assert.Equal("DN0015", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task DateTimeUtcNow_IsReportedEvenInBoundaries_AllowedNowhere()
    {
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(UtcNowSource, "Denice.Boundaries"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task Stopwatch_IsReported()
    {
        const string source = """
            using System.Diagnostics;

            public class Sample
            {
                public Stopwatch Timer() => Stopwatch.StartNew();
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Engine"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task DateTimeOffsetUtcNow_IsReported()
    {
        const string source = """
            using System;

            public class Sample
            {
                public DateTimeOffset When() => DateTimeOffset.UtcNow;
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Engine"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task ConstructingADateTimeValue_IsNotReported()
    {
        // Building or comparing DateTime values is fine; only reading the ambient clock is banned.
        const string source = """
            using System;

            public class Sample
            {
                public DateTime Epoch() => new DateTime(1970, 1, 1);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task TimeProviderSystem_OutsideComposition_IsReported()
    {
        // A direct TimeProvider acquisition outside Engine's registration method is RED — code gets the clock from the
        // lookup with ServiceLookup.Get<TimeProvider>().
        const string source = """
            using System;

            public class Sample
            {
                public TimeProvider Clock() => TimeProvider.System;
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Engine"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task TimeProviderSystem_InEngineRegistrationRegister_IsNotReported()
    {
        // TimeProvider.System is legal inside Registration in Denice.Engine — whose Register method registers the
        // clock with the lookup. This is the construction site the clock is acquired at. DN0015 keeps its TYPE-level
        // test, so anywhere inside that class qualifies, the lambda the clock is registered through included.
        Assert.Empty(await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(
            RegistrationInEngineSource, "Denice.Engine"));
    }

    [Fact]
    public async Task TimeProviderSystem_InAnotherAssemblysRegistration_IsReported()
    {
        // The site proved from the other side: the construction-site exemption is anchored on Registration in
        // Denice.Engine, so Denice.Boundaries' own Registration does not carry it.
        const string source = """
            using System;

            namespace Denice.Boundaries
            {
                internal static class Registration
                {
                    private static TimeProvider Compose() => TimeProvider.System;
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Boundaries"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task TimeProviderSystem_InSameNamedContainerInAnotherAssembly_IsReported()
    {
        // The construction-site identity is the namespace-plus-assembly conjunction, so a class merely NAMED
        // Registration in the Denice.Engine namespace but compiled elsewhere cannot self-grant the exemption.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(
                RegistrationInEngineSource, "Denice.Engine.Decoy"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task TimeProviderSystem_InTestHelpers_IsReported()
    {
        // Engine's Registration is the ONLY construction site: the test helpers have none. A test that wants a clock
        // puts a FakeTimeProvider on its layer, and one that falls through gets production's, registered in Engine.
        const string source = """
            using System;

            namespace Denice.TestHelpers
            {
                public static class TestLookup
                {
                    private static TimeProvider Compose() => TimeProvider.System;
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.TestHelpers"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task TimeProviderSystem_InProgramCaller_IsReported()
    {
        // The composition CALLER (Program in Denice.Runtime, compiled into the real assembly name "Denice.Runtime") is NOT the
        // clock construction site: Program only starts the lookup, it does not acquire the clock. So a direct
        // TimeProvider.System there is RED.
        const string source = """
            using System;

            namespace Denice.Runtime
            {
                internal static class Program
                {
                    private static TimeProvider Compose() => TimeProvider.System;
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Runtime"));
        Assert.Equal("DN0015", diagnostic.Id);
    }

    [Fact]
    public async Task InjectedClockInstanceCall_IsNotReported()
    {
        // An instance call on an already-injected clock is not an acquisition and stays legal.
        const string source = """
            using System;

            public class Sample
            {
                private readonly TimeProvider clock;

                public Sample(TimeProvider clock) => this.clock = clock;

                public DateTimeOffset Now() => this.clock.GetUtcNow();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<TimeMustUseTimeProviderAnalyzer>(source, "Denice.Engine"));
    }
}
