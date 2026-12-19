// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0116: no native code in a production assembly that is not a <c>*.Native</c> assembly. Each kind of native code is
/// reported in a plain production assembly, and the same code is silent in a <c>*.Native</c> production assembly, in a test
/// assembly, and in a compilation given no categories file.
/// </summary>
public class NativeCodeOnlyInNativeAssemblyAnalyzerTests
{
    private const string Production = "Denice.Product";
    private const string Native = "Denice.Product.Native";
    private const string Test = "Denice.Product.Tests";

    // The categories file as eng/binary-categories.targets writes it.
    private const string Yaml = """
        binaries:
          - name: Denice.Product
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
          - name: Denice.Product.Native
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: []
          - name: Denice.Product.Tests
            type: test
            language: dotnet
            references: []
            internalsVisibleTo: []
        """;

    // One of each kind of native code, all internal (DN0116 is not about the public surface).
    private const string EveryKind = """
        using System;
        using System.Runtime.InteropServices;

        internal static class Imports
        {
            [DllImport("libc", EntryPoint = "getpid")]
            internal static extern int GetPid();
        }

        internal unsafe class Holder
        {
            private nint handle;

            internal nuint Size { get; set; }

            internal delegate void Callback(nint context);

            internal int Use(delegate* unmanaged<int> call)
            {
                int value = Imports.GetPid();
                int error = Marshal.GetLastPInvokeError();
                bool loaded = NativeLibrary.TryLoad("libc", out _);
                fixed (nint* pointer = &handle)
                {
                }

                return value + error + (loaded ? 1 : 0) + call();
            }
        }

        internal interface IReader
        {
            void Read(IntPtr buffer);
        }
        """;

    [Fact]
    public async Task EveryKindOfNativeCode_InAPlainProductionAssembly_IsReported()
    {
        string[] messages = Messages(await RunAsync(EveryKind, Production));

        Assert.Contains(messages, message => message.StartsWith("'Imports.GetPid()' is native code (a P/Invoke)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'Imports.GetPid()' is native code (a P/Invoke) in Denice.Product", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("(a Marshal use)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("(a NativeLibrary use)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("(a function-pointer call)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'UnsafeKeyword' is native code (unsafe code)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'FixedStatement' is native code (unsafe code)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'AddressOfExpression' is native code (unsafe code)", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'Holder.handle' is native code (the native type 'nint')", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'Holder.Size' is native code (the native type 'nuint')", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'Holder.Callback' is native code (the native type 'nint')", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'Holder.Use(delegate* unmanaged<int>)' is native code (the native type", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.StartsWith("'IReader.Read(nint)' is native code (the native type 'nint')", StringComparison.Ordinal));
        Assert.All(messages, message => Assert.EndsWith("move it into a *.Native assembly behind an interface", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThePInvokeCall_IsReportedWhereItIsMade()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(EveryKind, Production);

        Assert.Contains(diagnostics, diagnostic => string.Equals(AnalyzerRunner.SpanText(EveryKind, diagnostic), "Imports.GetPid()", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRule_FailsTheBuild()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(EveryKind, Production);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity));
    }

    [Fact]
    public async Task ManagedCode_IsSilent()
    {
        const string source = """
            using System;
            using System.Runtime.InteropServices;

            internal sealed class Managed
            {
                private readonly byte[] buffer = new byte[4];

                internal int Sum(ReadOnlySpan<byte> bytes) => MemoryMarshal.Cast<byte, int>(bytes)[0] + buffer.Length;
            }
            """;

        Assert.Empty(await RunAsync(source, Production));
    }

    [Theory]
    [InlineData(Native)]
    [InlineData(Test)]
    public async Task NativeCode_InANativeOrATestAssembly_IsSilent(string assembly) =>
        Assert.Empty(await RunAsync(EveryKind, assembly));

    [Fact]
    public async Task ACompilationGivenNoCategoriesFile_IsSilent() =>
        Assert.Empty(await AnalyzerRunner.RunAsync<NativeCodeOnlyInNativeAssemblyAnalyzer>(
            EveryKind, Production, ImmutableArray<AdditionalText>.Empty, allowUnsafe: true));

    private static string[] Messages(ImmutableArray<Diagnostic> diagnostics) =>
        diagnostics
            .Select(diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assembly) =>
        await AnalyzerRunner.RunAsync<NativeCodeOnlyInNativeAssemblyAnalyzer>(
            source,
            assembly,
            ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml)),
            allowUnsafe: true).ConfigureAwait(false);
}
