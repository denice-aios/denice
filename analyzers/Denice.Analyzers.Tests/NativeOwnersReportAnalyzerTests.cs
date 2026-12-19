// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0118, the native owners report: one record per production type, per member whose signature carries a native value
/// (a Denice Handle included), per reference to another Denice type or member, and per call that hands a native value from
/// one type to another; nothing for a test assembly.
/// </summary>
public class NativeOwnersReportAnalyzerTests
{
    private const string Production = "Denice.Product";

    private const string Source = """
        using System;
        using System.Runtime.InteropServices;
        using Denice.Abstractions.Contracts;

        namespace Denice.Abstractions.Contracts
        {
            public abstract record Handle;

            public abstract record Handle<T>(T Value) : Handle
                where T : notnull;
        }

        namespace Denice.Product
        {
            internal static class Native
            {
                [DllImport("native")]
                internal static extern nint Open();
            }

            internal sealed class WindowState
            {
                internal nint Window;
            }

            internal sealed record WindowReference(WindowState Value) : Handle<WindowState>(Value);

            internal sealed record Display(nint Value) : Handle<nint>(Value);

            internal interface IWindows
            {
                Handle Open();

                void Close(Handle window);
            }

            internal sealed class Windows : IWindows, IDisposable
            {
                public Handle Open() => new WindowReference(new WindowState { Window = Native.Open() });

                public void Close(Handle window)
                {
                }

                public void Dispose()
                {
                }
            }

            internal sealed class User
            {
                internal void Run(IWindows windows) => windows.Close(windows.Open());
            }
        }
        """;

    // What User.Run hands across: the window it gets back from Open, and the window it gives to Close.
    private static readonly string[] UserCrossings =
    {
        "crossing|Denice.Product.User|Denice.Product.IWindows::Close|argument 'window' (Handle)",
        "crossing|Denice.Product.User|Denice.Product.IWindows::Open|return (Handle)",
    };

    [Fact]
    public async Task EachType_IsReportedWithItsHandleAndNativeFacts()
    {
        string[] records = await RunAsync(Source, Production);

        Assert.Contains("type|Denice.Product.WindowReference|record|0|0|Denice.Product.WindowState|Class|1|0|-|Internal|", records);
        Assert.Contains("type|Denice.Product.Display|record|0|0|nint|raw|0|0|-|Internal|", records);
        Assert.Contains("type|Denice.Product.WindowState|Class|0|0|-|-|-|1|-|Internal|", records);
        Assert.Contains("type|Denice.Product.Windows|Class|1|0|-|-|-|0|-|Internal|Denice.Product.IWindows", records);
    }

    [Fact]
    public async Task AMemberWhoseSignatureCarriesAHandleOrANativeValue_IsReported()
    {
        string[] records = await RunAsync(Source, Production);

        Assert.Contains("member|Denice.Product.IWindows|Open|Method|Public|0|-", records);
        Assert.Contains("member|Denice.Product.IWindows|Close|Method|Public|0|-", records);
        Assert.Contains("member|Denice.Product.WindowState|Window|Field|Internal|0|-", records);
        Assert.Contains("member|Denice.Product.Native|Open|Method|Internal|1|pinvoke", records);
        Assert.DoesNotContain(records, record => record.StartsWith("member|Denice.Product.User|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACallThatHandsANativeValueToAnotherType_IsACrossing()
    {
        string[] crossings = (await RunAsync(Source, Production)).Where(record => record.StartsWith("crossing|", StringComparison.Ordinal)).ToArray();

        Assert.Equal(UserCrossings, crossings);
    }

    [Fact]
    public async Task AReferenceToAnotherDeniceTypeOrMember_IsReportedWithItsFile()
    {
        string[] records = await RunAsync(Source, Production);

        Assert.Contains(records, record => record.StartsWith("reference|Denice.Product.User|Denice.Product.IWindows::Close|", StringComparison.Ordinal));
        Assert.Contains(records, record => record.StartsWith("reference|Denice.Product.Windows|Denice.Product.WindowReference|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ATestAssembly_IsNotRead() =>
        Assert.Empty(await RunAsync(Source, "Denice.Product.Tests"));

    private static Task<string[]> RunAsync(string source, string assemblyName) =>
        ReportRuleRunner.RunAsync(new NativeOwnersReportAnalyzer(), NativeOwnersReportAnalyzer.DiagnosticId, source, assemblyName);
}
