// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class OneOwnerPerInterfaceAnalyzerTests
{
    // SharedAnalyzerSources.AbstractionsPrefix declares IFileReader, one of the owner interfaces the rule guards
    // (OwnedPrimitives.OwnerInterfaces). It is prepended to every IFileReader source below.

    // A Fake (InMemoryFileSystem) and a Wrap proxy base (RecordingFileReader) legitimately co-implement the same owner
    // interface — exactly what the test system (test-system decision) ships per service. In a shipping assembly this is
    // the second-implementer trick and RED; in the test/TestHelpers assemblies it is legitimate and gated off.
    private const string FakeAndProxySource = SharedAnalyzerSources.AbstractionsPrefix + """

        namespace Denice.TestHelpers
        {
            public sealed class InMemoryFileSystem : Denice.Abstractions.Contracts.IFileReader { }
            public class RecordingFileReader : Denice.Abstractions.Contracts.IFileReader { }
        }
        """;

    // Every owner interface the rule guards, each in Denice.Abstractions.Contracts: the four filesystem owners, the
    // environment, randomness, console and build-info owners, and the platform file system and system.
    public static TheoryData<string> OwnerInterfaces => new()
    {
        "IFileReader",
        "IDirectoryEnumerator",
        "IFileWriter",
        "IDirectoryWriter",
        "IEnvironment",
        "IRandomGenerator",
        "IConsole",
        "IBuildInfo",
        "IPlatformFileSystem",
        "IPlatformSystem",
    };

    [Fact]
    public async Task SecondImplementerOfOwnerInterface_IsReported()
    {
        // Two source classes implement the owned interface IFileReader; the second is RED, closing the trick of adding
        // ': IFileReader' with stub members to an inconvenient class to launder a raw call past the single-owner
        // exemption.
        string source = SharedAnalyzerSources.AbstractionsPrefix + """

            namespace App
            {
                public sealed class FileReader : Denice.Abstractions.Contracts.IFileReader { }
                public sealed class SneakyFileReader : Denice.Abstractions.Contracts.IFileReader { }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(source));
        Assert.Equal("DN0025", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("IFileReader", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OwnerInterfaces))]
    public async Task SecondImplementerOfEachOwnerInterface_IsReported(string ownerInterface)
    {
        // The guarded set is every owned boundary service whose one implementing class owns raw primitives, so a second
        // implementer of any of them is RED, not only of the filesystem owners.
        string source = $$"""
            namespace Denice.Abstractions.Contracts
            {
                public interface {{ownerInterface}} { }
            }

            namespace App
            {
                public sealed class Owner : Denice.Abstractions.Contracts.{{ownerInterface}} { }
                public sealed class Sneaky : Denice.Abstractions.Contracts.{{ownerInterface}} { }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(source));
        Assert.Equal("DN0025", diagnostic.Id);
        Assert.Contains(ownerInterface, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleImplementerOfOwnerInterface_IsNotReported()
    {
        string source = SharedAnalyzerSources.AbstractionsPrefix + """

            namespace App
            {
                public sealed class FileReader : Denice.Abstractions.Contracts.IFileReader { }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(source));
    }

    [Fact]
    public async Task FakeAndProxyOfSameOwnerInterface_InTestHelpers_IsNotReported()
    {
        // Denice.TestHelpers ships BOTH a fake and a Wrap proxy per service; two implementers of the same owner
        // interface there is legitimate, not the second-implementer trick. DN0025 is a shipping-code invariant and is
        // gated off the test-only helpers assembly.
        Assert.Empty(
            await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(FakeAndProxySource, "Denice.TestHelpers"));
    }

    [Fact]
    public async Task FakeAndProxyOfSameOwnerInterface_InTestProject_IsNotReported()
    {
        // A .Tests project is also part of the test system and is gated off the same way (TestAssembly.IsTestAssembly).
        Assert.Empty(
            await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(FakeAndProxySource, "Denice.Engine.Tests"));
    }

    [Fact]
    public async Task SecondImplementerOfOwnerInterface_InShippingAssembly_IsReported()
    {
        // In a SHIPPING assembly the single-owner invariant holds: the same fake-plus-proxy pair is the
        // second-implementer trick and RED.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(FakeAndProxySource, "Denice.Boundaries"));
        Assert.Equal("DN0025", diagnostic.Id);
        Assert.Contains("IFileReader", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondImplementerThatIsAStruct_InShippingAssembly_IsReported()
    {
        // A struct (or record struct) declaring ': IFileReader' as a SECOND implementer must be caught too: the boundary
        // rules accept any named type implementing the owner interface as the exempt owner (no TypeKind gate), so a
        // struct owner would otherwise launder a raw call yet slip this duplicate scan. It is RED in a shipping assembly.
        string source = SharedAnalyzerSources.AbstractionsPrefix + """

            namespace App
            {
                public sealed class FileReader : Denice.Abstractions.Contracts.IFileReader { }
                public struct SneakyFileReader : Denice.Abstractions.Contracts.IFileReader { }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(source));
        Assert.Equal("DN0025", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("IFileReader", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoImplementersOfNonOwnerInterface_IsNotReported()
    {
        // The rule only guards the owner interfaces; an ordinary interface may have any number of implementers. An
        // owner interface is present beside it, yet IWidget — not one of them — is correctly excluded.
        string source = SharedAnalyzerSources.AbstractionsPrefix + """

            namespace App
            {
                public interface IWidget { }
                public sealed class RedWidget : IWidget { }
                public sealed class BlueWidget : IWidget { }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<OneOwnerPerInterfaceAnalyzer>(source));
    }
}
