// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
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

    // A creating call whose return is the name (glCreateProgram: no out, ref or pointer argument), kept in a property and
    // handed to another type.
    private const string ProgramSource = """
        using System.Runtime.InteropServices;

        namespace Denice.Product
        {
            internal static class Gl
            {
                [DllImport("gl", EntryPoint = "glCreateProgram")]
                internal static extern uint CreateProgram();
            }

            internal sealed class Programs
            {
                internal uint Program { get; } = Gl.CreateProgram();
            }

            internal sealed class Shader
            {
                internal void Attach(uint program)
                {
                }
            }

            internal sealed class Renderer
            {
                internal void Run(Programs programs, Shader shader) => shader.Attach(programs.Program);
            }
        }
        """;

    // Another Denice assembly's members, which the product reads integers from: the library's own report decides whether
    // they carry a native name.
    private const string LibrarySource = """
        namespace Denice.Library
        {
            public sealed class Textures
            {
                public uint Texture { get; set; }

                public uint Make() => 0;
            }
        }
        """;

    private const string CandidateSource = """
        using Denice.Library;

        namespace Denice.Product
        {
            internal sealed class Cuda
            {
                internal void Register(uint texture)
                {
                }

                internal void Use(uint pointer)
                {
                }
            }

            internal sealed class Recorder
            {
                internal void Run(Textures textures, Cuda cuda)
                {
                    uint texture = textures.Texture;
                    cuda.Register(texture);
                    cuda.Use(textures.Make());
                }
            }
        }
        """;

    // EGL and GLES functions called through [UnmanagedFunctionPointer] delegates nested in another class (EglGraphics and
    // GlesFunctions): a native value and a native name handed to them, and one handed back, stay in native code.
    private const string NativeDelegateSource = """
        using System.Runtime.InteropServices;

        namespace Denice.Product
        {
            internal static class GlesFunctions
            {
                [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
                internal delegate nint FenceSyncFunction(nint display, uint type);

                [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
                internal delegate void GenTexturesFunction(int count, out uint texture);

                [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
                internal delegate void BindTextureFunction(uint target, uint texture);
            }

            internal sealed class EglGraphics
            {
                private readonly GlesFunctions.FenceSyncFunction _fenceSync = null!;
                private readonly GlesFunctions.GenTexturesFunction _genTextures = null!;
                private readonly GlesFunctions.BindTextureFunction _bindTexture = null!;
                private nint _display;
                private nint _fence;

                internal void Draw()
                {
                    _fence = _fenceSync(_display, 0x9117);
                    _genTextures(1, out uint texture);
                    _bindTexture(0x0DE1, texture);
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

    // What Renderer.Run hands across: the program name glCreateProgram returned, kept in Programs.Program.
    private static readonly string[] ProgramCrossings =
    {
        "crossing|Denice.Product.Renderer|Denice.Product.Shader::Attach|argument 'program' (uint, native name)",
    };

    // What Recorder.Run reads from the library and hands on: each names the library member the library's own report decides.
    private static readonly string[] NameCandidates =
    {
        "namecandidate|Denice.Product.Recorder|Denice.Library.Textures::Make|return (uint, native name)|Denice.Library.Textures::Make",
        "namecandidate|Denice.Product.Recorder|Denice.Product.Cuda::Register|argument 'texture' (uint, native name)|Denice.Library.Textures::Texture",
        "namecandidate|Denice.Product.Recorder|Denice.Product.Cuda::Use|argument 'pointer' (uint, native name)|Denice.Library.Textures::Make",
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
    public async Task ACreatingCallsReturn_IsANativeName_WhenItHasNoOutRefOrPointerArgument()
    {
        string[] records = await RunAsync(ProgramSource, Production);

        Assert.Contains("name|Denice.Product.Programs::Program", records);
        Assert.Equal(ProgramCrossings, records.Where(record => record.StartsWith("crossing|", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task AnIntegerReadFromAnotherAssemblysMember_IsANameCandidateNamingThatMember()
    {
        string[] records = await RunWithLibraryAsync(LibrarySource, CandidateSource);

        Assert.Equal(NameCandidates, records.Where(record => record.StartsWith("namecandidate|", StringComparison.Ordinal)).ToArray());
        Assert.DoesNotContain(records, record => record.StartsWith("crossing|", StringComparison.Ordinal) || record.StartsWith("name|", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACallIntoANativeDelegate_IsANativeCall_NotACrossing()
    {
        string[] records = await RunAsync(NativeDelegateSource, Production);

        Assert.Contains("member|Denice.Product.EglGraphics|_fence|Field|Private|0|-", records);
        Assert.DoesNotContain(records, record => record.StartsWith("crossing|", StringComparison.Ordinal) || record.StartsWith("namecandidate|", StringComparison.Ordinal));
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

    // Compiles the library as Denice.Library and the source as the product assembly referencing it, and runs DN0119 on the product.
    private static async Task<string[]> RunWithLibraryAsync(string librarySource, string source)
    {
        Compilation library = await DisposeOwnedObjectsRunner.CompileAsync(librarySource, "Denice.Library").ConfigureAwait(false);
        Compilation product = await DisposeOwnedObjectsRunner.CompileAsync(source, Production, referenced: new[] { library }).ConfigureAwait(false);
        return await ReportRuleRunner.RunAsync(new NativeOwnersReportAnalyzer(), NativeOwnersReportAnalyzer.DiagnosticId, product).ConfigureAwait(false);
    }

    private static Task<string[]> RunAsync(string source, string assemblyName) =>
        ReportRuleRunner.RunAsync(new NativeOwnersReportAnalyzer(), NativeOwnersReportAnalyzer.DiagnosticId, source, assemblyName);
}
