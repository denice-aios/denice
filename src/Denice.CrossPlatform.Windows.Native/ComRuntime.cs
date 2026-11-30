// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IComRuntime"/> adapter: the single owner of <c>ole32</c> in the native owner table. Its
/// <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a <c>private</c>
/// constructor and handed out only as its interface.
/// </summary>
internal sealed partial class ComRuntime : IComRuntime
{
    private const string Ole32 = "ole32";

    // COINIT_MULTITHREADED.
    private const uint Multithreaded = 0;

    // Private constructor (Wall 1): only this class constructs it.
    private ComRuntime()
    {
    }

    /// <summary>Gets the COM runtime owner, as its interface.</summary>
    internal static IComRuntime Shared { get; } = new ComRuntime();

    /// <inheritdoc />
    public int InitializeMultithreaded() => CoInitializeEx(0, Multithreaded);

    /// <inheritdoc />
    public void Uninitialize() => CoUninitialize();

    /// <inheritdoc />
    public int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance)
    {
        // COM's contract: a failed creation hands back no object, whatever the server wrote.
        int status = CoCreateInstance(in clsid, outer, context, in iid, out instance);
        if (status < 0)
        {
            instance = 0;
        }

        return status;
    }

    /// <inheritdoc />
    public nint AllocateTaskMemory(nuint bytes)
    {
        nint memory = CoTaskMemAlloc(bytes);
        return memory != 0 ? memory : throw new InvalidOperationException("CoTaskMemAlloc returned no memory for a COM out parameter.");
    }

    [LibraryImport(Ole32, EntryPoint = "CoInitializeEx")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CoInitializeEx(nint reserved, uint flags);

    [LibraryImport(Ole32, EntryPoint = "CoUninitialize")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CoUninitialize();

    [LibraryImport(Ole32, EntryPoint = "CoCreateInstance")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport(Ole32, EntryPoint = "CoTaskMemAlloc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CoTaskMemAlloc(nuint bytes);
}
