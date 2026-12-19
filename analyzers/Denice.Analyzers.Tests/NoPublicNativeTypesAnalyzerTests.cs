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
/// DN0108: no native type on a production assembly's public surface. Each native kind is placed in each public
/// position, and each shape that is not native, not public, or not production is shown silent.
/// </summary>
public class NoPublicNativeTypesAnalyzerTests
{
    private const string RuleId = NoPublicNativeTypesAnalyzer.DiagnosticId;
    private const string Production = "Denice.Product";
    private const string Test = "Denice.Product.Tests";

    // The categories file as eng/binary-categories.targets writes it: one production assembly and one test assembly.
    private const string Yaml = """
        binaries:
          - name: Denice.Product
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

    // The native declarations every test can use: internal, so declaring them is never itself reported.
    private const string Natives = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using System.Runtime.InteropServices.Marshalling;

        [StructLayout(LayoutKind.Sequential)]
        internal struct SequentialStruct { public int X; }

        [StructLayout(LayoutKind.Explicit)]
        internal struct ExplicitStruct { [FieldOffset(0)] public int X; }

        internal struct HandleHolder { private nint _handle; }

        internal struct OuterHolder { private HandleHolder _inner; }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void NativeCallback(int value);

        [ComImport]
        [Guid("00000000-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IComThing { }

        [GeneratedComInterface]
        [Guid("11111111-0000-0000-C000-000000000046")]
        internal partial interface IGeneratedComThing { }

        """;

    [Theory]
    [InlineData("nint")]
    [InlineData("nuint")]
    [InlineData("System.IntPtr")]
    [InlineData("int*")]
    [InlineData("delegate* unmanaged<int, void>")]
    [InlineData("nint[]")]
    [InlineData("System.ReadOnlyMemory<nint>")]
    [InlineData("List<nint>")]
    public async Task ARawNativeType_InEveryPublicPosition_IsReported(string native)
    {
        string source = Natives + $$"""
            public unsafe class Surface
            {
                public {{native}} Field;
                public {{native}} Property { get; set; }
                public {{native}} this[{{native}} index] => default!;
                public {{native}} Method({{native}} parameter, ref {{native}} byRef, out {{native}} result) { result = default!; return default!; }
                public Surface({{native}} parameter) { }
                protected {{native}} ProtectedField;
                protected internal {{native}} ProtectedInternalField;
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source, Production);

        // Field, Property, indexer (type + parameter), Method (return + 3 parameters), constructor, two protected fields.
        Assert.Equal(11, Messages(diagnostics).Length);
    }

    [Theory]
    [InlineData("SequentialStruct")]
    [InlineData("ExplicitStruct")]
    [InlineData("HandleHolder")]
    [InlineData("OuterHolder")]
    [InlineData("NativeCallback")]
    [InlineData("IComThing")]
    [InlineData("IGeneratedComThing")]
    [InlineData("SequentialStruct[]")]
    [InlineData("IReadOnlyList<HandleHolder>")]
    public async Task ADeclaredNativeType_InAPublicSignature_IsReported(string native)
    {
        // The natives are internal, so making them public in a signature is a compile error; this declares public copies.
        string source = Natives.Replace("internal ", "public ", StringComparison.Ordinal) + $$"""
            public static class Surface
            {
                public static {{native}} Method() => default!;
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source, Production);

        Assert.Contains(Messages(diagnostics), message => message.Contains("Surface.Method", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SequentialStruct")]
    [InlineData("ExplicitStruct")]
    [InlineData("HandleHolder")]
    [InlineData("OuterHolder")]
    [InlineData("NativeCallback")]
    [InlineData("IComThing")]
    [InlineData("IGeneratedComThing")]
    public async Task APublicNativeTypeDeclaration_IsReportedWhereItIsDeclared(string native)
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(Natives.Replace("internal ", "public ", StringComparison.Ordinal), Production);

        Assert.Contains(Messages(diagnostics), message => message.StartsWith($"'{native}'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APublicDelegate_WithANativeSignature_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(Natives + "public delegate nint Callback(nint value);", Production);

        Assert.Contains(Messages(diagnostics), message => message.StartsWith("'Callback'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APublicEvent_OfANativeCallback_IsReported()
    {
        string source = Natives.Replace("internal delegate", "public delegate", StringComparison.Ordinal) + """
            public class Surface
            {
                public event NativeCallback Changed { add { } remove { } }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source, Production);

        Assert.Contains(Messages(diagnostics), message => message.Contains("Surface.Changed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APublicClass_ImplementingAComInterface_IsReported()
    {
        string source = Natives.Replace("internal interface IComThing", "public interface IComThing", StringComparison.Ordinal) + "public class Surface : IComThing { }";

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source, Production);

        Assert.Contains(Messages(diagnostics), message => message.StartsWith("'Surface'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APublicInterfaceMember_WithANativeParameter_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("public interface IProbe { void Record(nint handle); }", Production));

        Assert.Equal(RuleId, diagnostic.Id);
    }

    [Fact]
    public async Task AnOverride_WithAnInheritedNativeSignature_IsReported()
    {
        string source = """
            public abstract class Library { protected abstract void OnPaint(nint buffer); }
            public sealed class Renderer : Library { protected override void OnPaint(nint buffer) { } }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(source, Production);

        Assert.Contains(Messages(diagnostics), message => message.Contains("Renderer.OnPaint", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NativeTypes_ThatAreNotPublic_AreNotReported()
    {
        string source = Natives + """
            public unsafe class Surface
            {
                private nint _private;
                internal nint Internal;
                private protected nint PrivateProtected;
                internal void Method(nint handle, int* pointer, SequentialStruct value, NativeCallback callback, IComThing com) { }
                private sealed class Nested { public nint Handle; }
            }

            internal class Hidden
            {
                public nint Handle;
                public class InsideHidden { public nint Handle; }
            }

            public interface IPublic { void Run(); }

            public class Implementer : IPublic
            {
                void IPublic.Run() { }
                internal nint Handle;
            }
            """;

        Assert.Empty(await RunAsync(source, Production));
    }

    [Fact]
    public async Task ManagedTypes_InPublicSignatures_AreNotReported()
    {
        string source = """
            using System;
            using System.Runtime.InteropServices;
            using Microsoft.Win32.SafeHandles;

            [StructLayout(LayoutKind.Auto)]
            public readonly record struct Facts(string Name, int Count);

            public struct Plain { public int X; }

            public sealed class Surface
            {
                public Facts Facts { get; } = new("a", 1);
                public Plain Plain;
                public SafeFileHandle? File;
                public Span<int> Values => default;
                public long Address;
                public Func<int, int>? Callback;
            }
            """;

        Assert.Empty(await RunAsync(source, Production));
    }

    [Fact]
    public async Task ATestAssembly_IsNotChecked()
    {
        Assert.Empty(await RunAsync("public class Surface { public nint Handle; }", Test));
    }

    [Fact]
    public async Task ACompilation_GivenNoCategoriesFile_IsNotChecked()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<NoPublicNativeTypesAnalyzer>(
            "public class Surface { public nint Handle; }", Production, ImmutableArray<AdditionalText>.Empty));
    }

    // The messages of this rule's diagnostics, in the invariant culture.
    private static string[] Messages(ImmutableArray<Diagnostic> diagnostics) =>
        diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, RuleId, StringComparison.Ordinal))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assembly)
    {
        return await AnalyzerRunner.RunAsync<NoPublicNativeTypesAnalyzer>(
            source,
            assembly,
            ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml)),
            allowUnsafe: true).ConfigureAwait(false);
    }
}
