// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The native declarations the Resource rule (DN0114) and borrow rule (DN0115) tests share, and the one runner both use:
/// it compiles a fixture with the real <c>[Owned]</c> and <c>[Borrowed]</c> attributes, as the DN0109 and DN0110 tests do,
/// and returns only the asked rule's reports, each as its message.
/// </summary>
internal static class ResourceRuleSources
{
    /// <summary>A native library (open and close a handle), a SafeHandle over it, and Denice's own Handle records.</summary>
    internal const string Natives = """
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using Denice.Abstractions.Ownership;
        using Denice.Abstractions.Contracts;

        namespace Denice.Abstractions.Contracts
        {
            public abstract record Handle;

            public abstract record Handle<T>(T Value) : Handle;
        }

        internal static class Native
        {
            [DllImport("native")]
            internal static extern nint Open();

            [DllImport("native")]
            internal static extern void Close(nint handle);

            [DllImport("native")]
            internal static extern void OpenInto(out nint handle);

            internal static NativeHandle OpenHandle() => new NativeHandle();
        }

        internal sealed class NativeHandle : SafeHandle
        {
            public NativeHandle() : base(0, true)
            {
            }

            public override bool IsInvalid => handle == 0;

            protected override bool ReleaseHandle()
            {
                Native.Close(handle);
                return true;
            }
        }

        internal static class Wrapper
        {
            internal static nint Open() => Native.Open();

            internal static void OpenInto(out nint handle) => Native.OpenInto(out handle);
        }

        internal interface IOpener
        {
            nint Open();
        }

        internal sealed record Device(nint Value) : Handle<nint>(Value);

        internal static class Devices
        {
            internal static void Open(out Handle device) => device = new Device(Native.Open());
        }

        """;

    /// <summary>Runs one of the two rules over a fixture placed after <see cref="Natives"/>.</summary>
    /// <param name="analyzer">The rule's analyzer.</param>
    /// <param name="code">The fixture.</param>
    /// <returns>The rule's messages, sorted.</returns>
    internal static async Task<string[]> MessagesAsync(DiagnosticAnalyzer analyzer, string code)
    {
        string id = analyzer.SupportedDiagnostics[0].Id;
        ImmutableArray<Diagnostic> diagnostics = await DisposeOwnedObjectsRunner.RunAsync(analyzer, Natives + code).ConfigureAwait(false);
        Diagnostic[] ours = diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, id, System.StringComparison.Ordinal)).ToArray();
        foreach (Diagnostic diagnostic in ours)
        {
            diagnostic.AssertReported(id, DiagnosticSeverity.Info);
        }

        return ours.Select(diagnostic => diagnostic.Message()).OrderBy(message => message, System.StringComparer.Ordinal).ToArray();
    }
}
