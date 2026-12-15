// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0109 and a disposable returned as a task's result: whoever takes the result out of the task owns the object, as if
/// the task's method had returned it directly. <c>await task</c> is CA2000's own behaviour; <c>task.Result</c>,
/// <c>task.GetAwaiter().GetResult()</c> and a helper that takes a <c>Task&lt;T&gt;</c> and returns <c>T</c> are DN0109's
/// departures from CA2000, which reports the object even when the receiver disposes it.
/// </summary>
public class DisposeOwnedObjectsAnalyzerTaskResultTests
{
    private const string Types = """
        using System;
        using System.Threading.Tasks;

        internal sealed class A : IDisposable
        {
            public void Dispose()
            {
            }
        }

        internal class Creators
        {
            internal static async Task<A> MakeAsync()
            {
                await Task.Yield();
                return new A();
            }

            internal static Task<A> MakeFromResult() => Task.FromResult(new A());

            internal static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

            protected virtual T AwaitElsewhere<T>(Task<T> task) => task.Result;
        }

        """;

    // Each way of taking the result out of a task, with its creator, and whether CA2000 already gets it right.
    private static readonly (string Taken, bool Ca2000AgreesHere)[] AllForms =
    {
        ("await Creators.MakeAsync()", true),
        ("await Creators.MakeFromResult()", true),
        ("Creators.MakeAsync().Result", false),
        ("Creators.MakeFromResult().Result", false),
        ("Creators.MakeAsync().GetAwaiter().GetResult()", false),
        ("Creators.MakeFromResult().GetAwaiter().GetResult()", false),
        ("Creators.Await(Creators.MakeAsync())", false),
        ("Creators.Await(Creators.MakeFromResult())", false),
        ("AwaitElsewhere(Creators.MakeAsync())", false),
    };

    /// <summary>Gets each form, with whether CA2000 already reports nothing when the receiver disposes the object.</summary>
    public static TheoryData<string, bool> Forms { get; } = FormsData();

    /// <summary>Gets each form.</summary>
    public static TheoryData<string> Taken { get; } = new(AllForms.Select(form => form.Taken));

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task TheReceiverDisposesIt_NothingIsReported(string taken, bool ca2000AgreesHere)
    {
        (IReadOnlyList<string> ca2000, IReadOnlyList<string> dn0109) = await DisposeOwnedObjectsRunner.CompareAsync(Types + Receiver(taken, "a.Dispose();"));

        Assert.Empty(dn0109);
        Assert.Equal(ca2000AgreesHere, ca2000.Count == 0);
    }

    [Theory]
    [MemberData(nameof(Taken))]
    public async Task TheReceiverDoesNotDisposeIt_ItIsReportedAtTheReceiversCall_AsCa2000ReportsIt(string taken)
    {
        string source = Types + Receiver(taken, "a.GetHashCode();");

        (IReadOnlyList<string> ca2000, IReadOnlyList<string> dn0109) = await DisposeOwnedObjectsRunner.CompareAsync(source);
        Diagnostic diagnostic = Assert.Single(await DisposeOwnedObjectsRunner.RunAsync(new DisposeOwnedObjectsAnalyzer(), source));

        Assert.Single(ca2000);
        Assert.Equal(ca2000, dn0109);
        Assert.Equal(ReceiversCall(source), diagnostic.Location.SourceSpan.Start);
    }

    [Theory]
    [MemberData(nameof(Taken))]
    public async Task TheAsyncCreator_IsNeverReportedForReturningIt(string taken)
    {
        string source = Types + Receiver(taken, "a.GetHashCode();");
        int receiver = source.IndexOf("class Receiver", StringComparison.Ordinal);

        ImmutableArray<Diagnostic> diagnostics = await DisposeOwnedObjectsRunner.RunAsync(new DisposeOwnedObjectsAnalyzer(), source);

        Assert.All(diagnostics, diagnostic => Assert.True(diagnostic.Location.SourceSpan.Start > receiver));
    }

    private static TheoryData<string, bool> FormsData()
    {
        var data = new TheoryData<string, bool>();
        foreach ((string taken, bool agrees) in AllForms)
        {
            data.Add(taken, agrees);
        }

        return data;
    }

    private static int ReceiversCall(string source) =>
        source.IndexOf("Creators.Make", source.IndexOf("class Receiver", StringComparison.Ordinal), StringComparison.Ordinal);

    private static string Receiver(string taken, string use) =>
        "class Receiver : Creators { async Task M() { await Task.Yield(); var a = " + taken + "; " + use + " } }";
}
