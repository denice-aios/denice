// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0119, the native owners report: one record per production type, per member whose signature carries a native value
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

    // A GL-like library: glGenTextures fills a texture name, glGetError returns a status code (not a name).
    private const string NameSource = """
        using System.Runtime.InteropServices;

        namespace Denice.Product
        {
            internal static class Gl
            {
                [DllImport("gl", EntryPoint = "glGetError")]
                internal static extern uint GetError();

                [DllImport("cuda", EntryPoint = "cuMemAlloc_v2")]
                internal static extern int MemAlloc(out ulong pointer, nuint bytes);

                [DllImport("audio", EntryPoint = "AudioConverterNew")]
                internal static extern unsafe int ConverterNew(nint* converter);
            }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            internal delegate void GenTexturesFunction(int count, out uint texture);

            internal sealed class Textures
            {
                private readonly GenTexturesFunction _gen = null!;

                internal uint Make()
                {
                    _gen(1, out uint texture);
                    return texture;
                }

                internal uint Error() => Gl.GetError();
            }

            internal sealed class Texture
            {
                internal uint Name { get; set; }
            }

            internal sealed class Cuda
            {
                internal void Register(uint texture)
                {
                }

                internal void Check(uint status)
                {
                }

                internal void Use(ulong pointer)
                {
                }

                internal void Result(int status)
                {
                }
            }

            internal sealed class Recorder
            {
                internal void Run(Textures textures, Cuda cuda)
                {
                    var texture = new Texture { Name = textures.Make() };
                    Texture? maybe = texture;
                    cuda.Register(maybe?.Name ?? 0);
                    cuda.Check(textures.Error());
                    int status = Gl.MemAlloc(out ulong pointer, 8);
                    cuda.Use(pointer);
                    cuda.Result(status);
                    nint converter;
                    unsafe
                    {
                        cuda.Result(Gl.ConverterNew(&converter));
                    }
                }
            }
        }
        """;

    // What Recorder.Run hands across: the texture name it gets back from Make, and the name it gives to Register.
    private static readonly string[] NameCrossings =
    {
        "crossing|Denice.Product.Recorder|Denice.Product.Cuda::Register|argument 'texture' (uint, native name)",
        "crossing|Denice.Product.Recorder|Denice.Product.Cuda::Use|argument 'pointer' (ulong, native name)",
        "crossing|Denice.Product.Recorder|Denice.Product.Textures::Make|return (uint, native name)",
    };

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
    public async Task ANativeNameHandedToAnotherType_IsACrossing_AndAStatusCodeIsNot_EvenFromACreatingCall()
    {
        string[] records = await RunAsync(NameSource, Production);

        Assert.Equal(NameCrossings, records.Where(record => record.StartsWith("crossing|", StringComparison.Ordinal)).ToArray());
        Assert.Contains("name|Denice.Product.Texture::Name", records);
        Assert.Contains("name|Denice.Product.Textures::Make", records);
        Assert.DoesNotContain(records, record => record.Contains("Error", StringComparison.Ordinal) && record.StartsWith("name|", StringComparison.Ordinal));
        Assert.DoesNotContain(records, record => record.Contains("Result", StringComparison.Ordinal) && !record.StartsWith("reference|", StringComparison.Ordinal));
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
