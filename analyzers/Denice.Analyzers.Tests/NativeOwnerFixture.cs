// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The fixture native owner table the native-owner tests run the analyzers against (the production table holds only the
/// shared POSIX libc row until the per-OS owners land), and the source scaffolding that declares its owner interfaces. Every row is gated to
/// the Linux <c>*.Native</c> assembly except <c>IPlatformSystem</c>, gated to an ordinary enforced assembly so the tests
/// can tell "owner class" from "owner class in a *.Native assembly".
/// </summary>
internal static class NativeOwnerFixture
{
    /// <summary>The fixture owner interfaces' namespace.</summary>
    internal const string OwnersNamespace = "Native.Owners";

    /// <summary>The whole-library owner of <c>libasound.so.2</c>.</summary>
    internal const string AlsaOwner = "IAlsaPcm";

    /// <summary>The owner of the <c>libc.so.6</c> image-patching family (<c>mprotect</c>, <c>getpagesize</c>).</summary>
    internal const string PatcherOwner = "IImagePatcher";

    /// <summary>The owner of <c>libgstreamer-1.0.so.0</c>, whose row loads a packaged library.</summary>
    internal const string GstOwner = "IGstMedia";

    /// <summary>The owner of <c>IOKit</c>, gated to <see cref="PlainOwnerAssembly"/> (not a *.Native assembly).</summary>
    internal const string SystemOwner = "IPlatformSystem";

    /// <summary>A library the fixture table has no row for.</summary>
    internal const string UnownedLibrary = "libunowned.so.1";

    /// <summary>The whole library <see cref="AlsaOwner"/> owns.</summary>
    internal const string AlsaLibrary = "libasound.so.2";

    /// <summary>The umbrella library whose image-patching family <see cref="PatcherOwner"/> owns.</summary>
    internal const string LibC = "libc.so.6";

    /// <summary>The packaged library <see cref="GstOwner"/> owns.</summary>
    internal const string GstLibrary = "libgstreamer-1.0.so.0";

    /// <summary>The <c>*.Native</c> assembly the fixture's native owners compile into (enforced: it is not in the rollout).</summary>
    internal const string NativeAssembly = "Denice.CrossPlatform.Linux.Native";

    /// <summary>A different <c>*.Native</c> assembly, where no fixture owner lives.</summary>
    internal const string OtherNativeAssembly = "Denice.CrossPlatform.MacOS.Native";

    /// <summary>The ordinary enforced assembly <see cref="SystemOwner"/> is gated to.</summary>
    internal const string PlainOwnerAssembly = "Denice.Updates";

    /// <summary>An enforced assembly with no native owner.</summary>
    internal const string CleanAssembly = "Denice.Engine";

    /// <summary>The fixture owner interfaces, declared once for every fixture source.</summary>
    internal const string OwnerInterfaces = """
        namespace Native.Owners
        {
            public interface IAlsaPcm { }
            public interface IImagePatcher { }
            public interface IGstMedia { }
            public interface IPlatformSystem { }
        }
        """;

    /// <summary>Gets the fixture native owner table.</summary>
    internal static NativeOwnerTable Table { get; } = new(ImmutableArray.Create(
        NativeOwnerEntry.WholeLibrary(AlsaLibrary, OwnerRow.Of(OwnersNamespace, AlsaOwner, OwnerClass.InAssembly(NativeAssembly))),
        NativeOwnerEntry.Family(LibC, OwnerRow.Of(OwnersNamespace, PatcherOwner, OwnerClass.InAssembly(NativeAssembly)), "mprotect", "getpagesize"),
        NativeOwnerEntry.WholeLibrary(GstLibrary, OwnerRow.LoadingPackagedLibrary(OwnersNamespace, GstOwner, OwnerClass.InAssembly(NativeAssembly))),
        NativeOwnerEntry.WholeLibrary("IOKit", OwnerRow.Of(OwnersNamespace, SystemOwner, OwnerClass.InAssembly(PlainOwnerAssembly)))));

    /// <summary>
    /// Builds a fixture source: the owner interfaces, then one class <c>Fixture.Subject</c> implementing
    /// <paramref name="owner"/> (or nothing when it is empty) with <paramref name="members"/> as its body.
    /// </summary>
    /// <param name="owner">The simple name of the fixture owner interface the subject implements, or empty.</param>
    /// <param name="members">The subject's members.</param>
    /// <returns>The source.</returns>
    internal static string Subject(string owner, string members)
    {
        string implements = string.IsNullOrEmpty(owner) ? string.Empty : " : " + OwnersNamespace + "." + owner;
        return OwnerInterfaces + $$"""

            namespace Fixture
            {
                using System;
                using System.Runtime.InteropServices;

                public sealed unsafe class Subject{{implements}}
                {
            {{members}}
                }
            }
            """;
    }

    /// <summary>
    /// Builds a fixture source as <see cref="Subject"/> does, in a registration file that registers the subject as
    /// <paramref name="owner"/>'s service with <c>Registrar.Shared</c> (made once) or <c>Registrar.Each</c> (made per use).
    /// Run it with <see cref="RunInRegistrationFileAsync"/>.
    /// </summary>
    /// <param name="owner">The simple name of the fixture owner interface the subject implements.</param>
    /// <param name="members">The subject's members.</param>
    /// <param name="shared">Whether the subject is registered with <c>Shared</c>; <c>Each</c> otherwise.</param>
    /// <returns>The source.</returns>
    internal static string RegisteredSubject(string owner, string members, bool shared) =>
        ServiceRuleSources.Lookup + Subject(owner, members) + $$"""

            namespace Fixture
            {
                internal static class Registration
                {
                    internal static void Register(Denice.Composition.Registrar r) => r.{{(shared ? "Shared" : "Each")}}<{{OwnersNamespace}}.{{owner}}>(_ => new Subject());
                }
            }
            """;

    /// <summary>Runs <paramref name="analyzer"/> over <paramref name="source"/> as a <c>Registration.cs</c> of the native
    /// assembly, compiled with unsafe code allowed.</summary>
    /// <param name="analyzer">The analyzer, built over <see cref="Table"/>.</param>
    /// <param name="source">The fixture source, from <see cref="RegisteredSubject"/>.</param>
    /// <returns>The diagnostics the analyzer reported.</returns>
    internal static Task<ImmutableArray<Diagnostic>> RunInRegistrationFileAsync(DiagnosticAnalyzer analyzer, string source) =>
        AnalyzerRunner.RunAtPathAsync(analyzer, source, "src/" + NativeAssembly + "/Registration.cs", NativeAssembly, allowUnsafe: true);

    /// <summary>Runs <paramref name="analyzer"/> over <paramref name="source"/> compiled with unsafe code allowed.</summary>
    /// <param name="analyzer">The analyzer, built over <see cref="Table"/>.</param>
    /// <param name="source">The fixture source.</param>
    /// <param name="assemblyName">The assembly to compile it into.</param>
    /// <returns>The diagnostics the analyzer reported.</returns>
    internal static Task<ImmutableArray<Diagnostic>> RunAsync(DiagnosticAnalyzer analyzer, string source, string assemblyName) =>
        AnalyzerRunner.RunAsync(analyzer, source, assemblyName, allowUnsafe: true);

    /// <summary>
    /// Asserts that DN0105 reports both the unsafe modifier and the pointer type in each source, whichever class holds them.
    /// </summary>
    /// <param name="assemblyName">The assembly each source is compiled into.</param>
    /// <param name="sources">The sources, each holding one unsafe member with a pointer type.</param>
    /// <returns>The completion of the checks.</returns>
    internal static async Task AssertUnsafeReportedInEach(string assemblyName, params string[] sources)
    {
        foreach (string source in sources)
        {
            ImmutableArray<Diagnostic> reported = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), source, assemblyName, allowUnsafe: true).ConfigureAwait(false);
            Assert.Equal(2, reported.Length);
            Assert.All(reported, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
        }
    }
}
