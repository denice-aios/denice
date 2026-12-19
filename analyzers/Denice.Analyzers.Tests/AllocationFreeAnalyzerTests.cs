// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0118 (allocation-free): code marked <c>[AllocationFree]</c> and every method it calls, followed through the assembly's
/// own code, allocate no managed memory. Each kind of allocation is reported where it is; a call into an unmarked method of
/// the same assembly is followed; a call that cannot be followed is reported unless it reaches a marked member or one on the
/// library list; an interface or virtual call needs a marked member, whose implementations must be marked; a throw's
/// operand is not counted; and test assemblies are not checked.
/// </summary>
public class AllocationFreeAnalyzerTests
{
    // The attribute as Denice.Composition declares it, and a marked method's body to fill in.
    private const string Attribute = """
        namespace Denice.Composition
        {
            [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor | System.AttributeTargets.Property)]
            public sealed class AllocationFreeAttribute : System.Attribute
            {
            }
        }
        """;

    [Theory]
    [InlineData("_ = new object();", "creates a object")]
    [InlineData("_ = new int[4];", "creates an array of int[]")]
    [InlineData("System.Func<int> f = () => 1;", "makes a delegate from a lambda")]
    [InlineData("System.Action f = Clean;", "makes a delegate from a method")]
    [InlineData("object o = 1;", "boxes a int")]
    [InlineData("System.IComparable c = 1;", "boxes a int")]
    [InlineData("string s = text + text;", "concatenates strings")]
    [InlineData("string s = $\"{text}\";", "formats an interpolated string")]
    [InlineData("Many(1, 2);", "passes a params array")]
    [InlineData("System.Collections.Generic.List<int> l = [1, 2];", "creates a collection")]
    [InlineData("foreach (int i in sequence) { }", "loops with foreach over a class enumerator")]
    [InlineData("using (holder) { }", "disposes through a using")]
    [InlineData("_ = number.ToString();", "calls 'string int.ToString()'")]
    [InlineData("_ = System.Linq.Enumerable.Count(sequence);", "Enumerable.Count<TSource>(IEnumerable<TSource> source)', which is in another assembly")]
    [InlineData("list.Add(1);", "calls 'void List<T>.Add(T item)', which is in another assembly")]
    [InlineData("work(1);", "invokes a delegate, whose target is not known")]
    [InlineData("int n = 0; System.Func<int> f = () => n;", "makes a delegate from a lambda")]
    public async Task EachKindOfAllocation_IsReported(string statement, string expected)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Marked(statement)));

        Assert.Equal("DN0118", diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("int x = System.Math.Max(number, 2) + span.Length;")]
    [InlineData("System.Span<int> s = stackalloc int[4]; s[0] = 1;")]
    [InlineData("System.ReadOnlySpan<int> s = [1, 2, 3];")]
    [InlineData("foreach (int i in array) { }")]
    [InlineData("System.Threading.Interlocked.Increment(ref field);")]
    [InlineData("if (number < 0) { throw new System.ArgumentException(\"negative\"); }")]
    [InlineData("try { Clean(); } catch (System.Exception e) when (e.Message.Length > 0) { _ = e.ToString() + text; }")]
    [InlineData("Clean();")]
    [InlineData("int[] none = [];")]
    [InlineData("long now = clock.GetTimestamp();")]
    public async Task CodeThatAllocatesNothing_IsNotReported(string statement)
    {
        Assert.Empty(await RunAsync(Marked(statement)));
    }

    [Fact]
    public async Task AnAllocationInAnUnmarkedMethodItCalls_IsReportedThere()
    {
        const string Source = """
            namespace App
            {
                public sealed class C
                {
                    [Denice.Composition.AllocationFree]
                    public int Frame() => Step() + 1;

                    private int Step() => Deeper().Length;

                    private int[] Deeper() => new int[8];
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(Source));

        string message = diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("'int C.Frame()' is marked [AllocationFree], but creates an array of int[] in 'int[] C.Deeper()'", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInterfaceCall_NeedsAMarkedMember_AndEveryImplementationMarked()
    {
        const string Source = """
            namespace App
            {
                public interface IStep
                {
                    [Denice.Composition.AllocationFree]
                    int Marked();

                    int Unmarked();
                }

                public sealed class Clean : IStep
                {
                    [Denice.Composition.AllocationFree]
                    public int Marked() => 1;

                    public int Unmarked() => 2;
                }

                public sealed class Forgot : IStep
                {
                    public int Marked() => 3;

                    public int Unmarked() => 4;
                }

                public static class C
                {
                    [Denice.Composition.AllocationFree]
                    public static int Frame(IStep step) => step.Marked() + step.Unmarked();
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunAsync(Source);

        string[] messages = [.. diagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
        Assert.Equal(2, messages.Length);
        Assert.Contains(messages, m => m.Contains("'int Forgot.Marked()' overrides or implements it and is not marked", System.StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("calls 'int IStep.Unmarked()', which is chosen at run time and not marked [AllocationFree]", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVirtualCall_NeedsAMarkedMember_AndOverridesMarked()
    {
        const string Source = """
            namespace App
            {
                public class Base
                {
                    [Denice.Composition.AllocationFree]
                    public virtual int Step() => 1;
                }

                public sealed class Derived : Base
                {
                    public override int Step() => 2;
                }

                public static class C
                {
                    [Denice.Composition.AllocationFree]
                    public static int Frame(Base b) => b.Step();
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(Source));

        Assert.Contains("'int Derived.Step()' overrides or implements it and is not marked", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAsyncOrIteratorMethod_IsReported()
    {
        const string Source = """
            namespace App
            {
                public static class C
                {
                    [Denice.Composition.AllocationFree]
                    public static async System.Threading.Tasks.Task Later() => await System.Threading.Tasks.Task.CompletedTask;

                    [Denice.Composition.AllocationFree]
                    public static System.Collections.Generic.IEnumerable<int> Numbers()
                    {
                        yield return 1;
                    }
                }
            }
            """;

        string[] messages = [.. (await RunAsync(Source)).Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

        Assert.Contains(messages, m => m.Contains("is async, which allocates its state machine", System.StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("is an iterator, which allocates its enumerator", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("_ = point.ToString();", "calls 'string Point.ToString()', which the compiler makes and DN0118 cannot read")]
    [InlineData("_ = point.Equals(point);", "which the compiler makes and DN0118 cannot read")]
    [InlineData("_ = Lazy.Value;", "creates an array of int[] in the static initialization of 'Lazy'")]
    [InlineData("_ = Built.Read();", "creates a object in the static initialization of 'Built'")]
    [InlineData("_ = new Filled(1);", "creates an array of int[] in the field initializers of 'Filled'")]
    [InlineData("_ = PerThread.Value;", "reads the [ThreadStatic] field 'Value', whose storage the runtime allocates on each thread's first use")]
    [InlineData("_ = local.Value;", "ThreadLocal<T>.Value.get', which is in another assembly")]
    [InlineData("_ = System.TimeSpan.Zero;", "reads a static field of 'TimeSpan', in another assembly, whose static initialization DN0118 cannot see")]
    [InlineData("_ = string.Equals(\"a\", \"b\", System.StringComparison.CurrentCulture);", "StringComparison comparisonType)', which is in another assembly")]
    [InlineData("_ = System.MemoryExtensions.IndexOf(\"ab\".AsSpan(), \"b\".AsSpan(), System.StringComparison.CurrentCulture);", "StringComparison comparisonType)', which is in another assembly")]
    [InlineData("System.ReadOnlySpan<Point> points = default; _ = points.IndexOf(point);", "IndexOf<T>(ReadOnlySpan<T> span, T value)', which is in another assembly")]
    public async Task WhatAMarkedPathCannotShowAllocatesNothing_IsReportedWhereItIs(string statement, string expected)
    {
        string message = Assert.Single(await RunAsync(Typed(statement))).GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        Assert.True(message.Contains(expected, System.StringComparison.Ordinal), message);
    }

    [Theory]
    [InlineData("int x = point.X + point.Y;")]
    [InlineData("var held = new Held(1); _ = held.Value;")]
    [InlineData("_ = \"ab\".AsSpan().IndexOf('b');")]
    [InlineData("_ = string.Equals(\"a\", \"b\");")]
    [InlineData("System.ReadOnlySpan<int> values = default; _ = values.SequenceEqual(values);")]
    public async Task WhatIsShownToAllocateNothing_IsNotReported(string statement)
    {
        Assert.Empty((await RunAsync(Typed(statement))).Select(found => found.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task UnmarkedCode_IsNotChecked()
    {
        const string Source = """
            namespace App
            {
                public static class C
                {
                    public static object Make() => new object();
                }
            }
            """;

        Assert.Empty(await RunAsync(Source));
    }

    [Fact]
    public async Task ATestAssembly_IsNotChecked()
    {
        Assert.Empty(await RunAsync(Marked("_ = new object();"), "App.Tests"));
    }

    // A marked method running one statement, with the fields and helpers the statements use.
    private static string Marked(string statement) => $$"""
        namespace App
        {
            public sealed class Holder : System.IDisposable
            {
                public void Dispose()
                {
                }
            }

            public sealed class C
            {
                private static int field;
                private readonly int[] array = new int[4];
                private readonly System.Collections.Generic.List<int> list = new();
                private readonly System.Collections.Generic.IEnumerable<int> sequence = new int[2];
                private readonly System.Action<int> work = _ => { };
                private readonly string text = "a";
                private readonly int number = 1;
                private readonly int[] span = new int[2];
                private readonly Holder holder = new();
                private readonly System.TimeProvider clock = System.TimeProvider.System;

                [Denice.Composition.AllocationFree]
                public void Frame()
                {
                    {{statement}}
                }

                [Denice.Composition.AllocationFree]
                private static void Clean()
                {
                }

                private static void Many(params int[] values)
                {
                    _ = values;
                }
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assemblyName = "App") =>
        AnalyzerRunner.RunAsync<AllocationFreeAnalyzer>(Attribute + "\n" + source, assemblyName);

    // A marked method running one statement, with records, structs and static state to use.
    private static string Typed(string statement) => $$"""
        namespace App
        {
            using System;

            public readonly record struct Point(int X, int Y);

            public static class Lazy
            {
                public static readonly int[] Value = new int[8];
            }

            public static class Built
            {
                private static readonly object Made;

                static Built() => Made = new object();

                public static bool Read() => Made is null;
            }

            public readonly struct Filled(int size)
            {
                private readonly int[] _values = new int[size];

                public int Count => _values.Length;
            }

            public readonly struct Held(int value)
            {
                public int Value { get; } = value;
            }

            public static class PerThread
            {
                [System.ThreadStatic]
                public static int Value;
            }

            public sealed class C
            {
                private readonly Point point = new(1, 2);
                private readonly System.Threading.ThreadLocal<int> local = new();

                [Denice.Composition.AllocationFree]
                public void Frame()
                {
                    {{statement}}
                }
            }
        }
        """;
}
