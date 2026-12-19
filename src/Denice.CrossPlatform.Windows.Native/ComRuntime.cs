// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IComRuntime"/> adapter: the single owner of <c>ole32</c> and <c>combase</c> in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members, and its unsafe code (vtable calls, borrowed
/// memory, the addresses of its activation replacements) stays inside it. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out only as its interface. Its activation targets are native callback
/// slots: each is read only inside the <c>[UnmanagedCallersOnly]</c> replacement that libcef.dll calls.
/// </summary>
internal sealed unsafe partial class ComRuntime : IComRuntime
{
    private const string Ole32 = "ole32";
    private const string Combase = "combase.dll";

    // COINIT_MULTITHREADED.
    private const uint Multithreaded = 0;

    // E_POINTER.
    private const int InvalidPointer = unchecked((int)0x80004003);

    private static readonly StrategyBasedComWrappers Wrappers = new();
    private static IComActivationTarget? activation;
    private static IComActivationProbe? activationProbe;
    private static nint realActivateAudioInterface;

    /// <summary>Initializes a new instance of the <see cref="ComRuntime"/> class.</summary>
    internal ComRuntime()
    {
    }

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
    public nint CopyToTaskMemory(ReadOnlySpan<byte> bytes)
    {
        nint memory = CoTaskMemAlloc((nuint)Math.Max(1, bytes.Length));
        if (memory == 0)
        {
            throw new InvalidOperationException("CoTaskMemAlloc returned no memory for a COM out parameter.");
        }

        bytes.CopyTo(new Span<byte>((void*)memory, bytes.Length));
        return memory;
    }

    /// <inheritdoc />
    public void FreeTaskMemory(nint memory) => FreeOwnedTaskMemory(memory);

    /// <inheritdoc />
    public nint Expose(object instance, in Guid iid)
    {
        ArgumentNullException.ThrowIfNull(instance);
        nint unknown = Wrappers.GetOrCreateComInterfaceForObject(instance, CreateComInterfaceFlags.None);
        nint result = QueryInterface(unknown, iid);
        _ = Release(unknown);
        return result;
    }

    /// <inheritdoc />
    public T Wrap<T>(nint pointer)
        where T : class
    {
        ArgumentOutOfRangeException.ThrowIfZero(pointer);
        return (T)Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
    }

    /// <inheritdoc />
    public nint QueryInterface(nint unknown, in Guid iid)
    {
        ArgumentOutOfRangeException.ThrowIfZero(unknown);
        Guid asked = iid;
        nint result = 0;
        int status = ((delegate* unmanaged[MemberFunction]<nint, Guid*, nint*, int>)(*(nint**)unknown)[0])(unknown, &asked, &result);
        return status == 0 ? result : 0;
    }

    /// <inheritdoc />
    public uint Release(nint unknown) =>
        unknown == 0 ? 0 : ((delegate* unmanaged[MemberFunction]<nint, uint>)(*(nint**)unknown)[2])(unknown);

    /// <inheritdoc />
    public int CallMethod(nint instance, int slot, nint pointer, int value)
    {
        ArgumentOutOfRangeException.ThrowIfZero(instance);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        return ((delegate* unmanaged[MemberFunction]<nint, nint, int, int>)(*(nint**)instance)[slot])(instance, pointer, value);
    }

    /// <inheritdoc />
    public Span<T> Borrow<T>(nint address, int count)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0)
        {
            return [];
        }

        ArgumentOutOfRangeException.ThrowIfZero(address);
        return new Span<T>((void*)address, count);
    }

    /// <inheritdoc />
    public bool Store<T>(nint address, T value)
        where T : unmanaged
    {
        if (address == 0)
        {
            return false;
        }

        *(T*)address = value;
        return true;
    }

    /// <inheritdoc />
    public string ReadString(nint text) => text == 0 ? string.Empty : new string((char*)text);

    /// <inheritdoc />
    public ComActivationHooks HookActivation(IComActivationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Volatile.Write(ref activation, target);
        return new ComActivationHooks(
            (nint)(delegate* unmanaged<nint, nint, uint, nint, nint, int>)&CreateInstanceReplacement,
            (nint)(delegate* unmanaged<nint, uint, nint, nint, nint, int>)&GetClassObjectReplacement);
    }

    /// <inheritdoc />
    public WinRtActivationHooks HookWinRtActivation(IComActivationProbe probe, nint activateAudioInterface)
    {
        ArgumentNullException.ThrowIfNull(probe);
        Volatile.Write(ref activationProbe, probe);
        Volatile.Write(ref realActivateAudioInterface, activateAudioInterface);
        return new WinRtActivationHooks(
            (nint)(delegate* unmanaged<nint, nint, int>)&ActivateInstanceReplacement,
            (nint)(delegate* unmanaged<nint, nint, nint, int>)&GetActivationFactoryReplacement,
            activateAudioInterface == 0 ? 0 : (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, int>)&ActivateAudioInterfaceReplacement);
    }

    /// <summary>
    /// Frees memory from the COM task allocator (<c>CoTaskMemFree</c>); zero is ignored. A <see cref="TaskMemoryHandle"/>
    /// calls it when it is disposed or finalized, when no lookup may be at hand.
    /// </summary>
    /// <param name="memory">The memory.</param>
    internal static void FreeOwnedTaskMemory(nint memory)
    {
        if (memory != 0)
        {
            CoTaskMemFree(memory);
        }
    }

    /// <summary>
    /// libcef.dll's <c>CoCreateInstance</c>, translated for the activation target: the target creates the object, and the
    /// replacement writes it through the caller's out pointer.
    /// </summary>
    /// <param name="target">The activation target, from the replacement's slot.</param>
    /// <param name="clsid">The class.</param>
    /// <param name="outer">The aggregating object.</param>
    /// <param name="context">The CLSCTX.</param>
    /// <param name="iid">The interface.</param>
    /// <param name="instance">The caller's out pointer.</param>
    /// <returns>The HRESULT.</returns>
    internal static int CreateInstanceCall(IComActivationTarget target, nint clsid, nint outer, uint context, nint iid, nint instance)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (clsid == 0 || iid == 0 || instance == 0)
        {
            return InvalidPointer;
        }

        int status = target.CreateInstance(*(Guid*)clsid, outer, context, *(Guid*)iid, out nint created);
        *(nint*)instance = created;
        return status;
    }

    [UnmanagedCallersOnly]
    private static int CreateInstanceReplacement(nint clsid, nint outer, uint context, nint iid, nint instance) =>
        CreateInstanceCall(Volatile.Read(ref activation)!, clsid, outer, context, iid, instance);

    [UnmanagedCallersOnly]
    private static int GetClassObjectReplacement(nint clsid, uint context, nint server, nint iid, nint instance)
    {
        if (clsid != 0)
        {
            Volatile.Read(ref activation)!.OnClassObject(*(Guid*)clsid);
        }

        return CoGetClassObject(clsid, context, server, iid, instance);
    }

    private static string ClassName(nint name)
    {
        char* text = WindowsGetStringRawBuffer(name, out uint length);
        return text == null ? string.Empty : new string(text, 0, (int)length);
    }

    [UnmanagedCallersOnly]
    private static int ActivateInstanceReplacement(nint classId, nint instance)
    {
        Volatile.Read(ref activationProbe)!.OnWinRtActivation("RoActivateInstance", ClassName(classId));
        return RoActivateInstance(classId, instance);
    }

    [UnmanagedCallersOnly]
    private static int GetActivationFactoryReplacement(nint classId, nint iid, nint factory)
    {
        Volatile.Read(ref activationProbe)!.OnWinRtActivation("RoGetActivationFactory", ClassName(classId));
        return RoGetActivationFactory(classId, iid, factory);
    }

    [UnmanagedCallersOnly]
    private static int ActivateAudioInterfaceReplacement(nint path, nint iid, nint parameters, nint handler, nint operation)
    {
        string device = path == 0 ? string.Empty : new string((char*)path);
        Volatile.Read(ref activationProbe)!.OnAudioInterfaceActivation(device, iid == 0 ? Guid.Empty : *(Guid*)iid);
        return ((delegate* unmanaged<nint, nint, nint, nint, nint, int>)Volatile.Read(ref realActivateAudioInterface))(path, iid, parameters, handler, operation);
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

    [LibraryImport(Ole32, EntryPoint = "CoGetClassObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CoGetClassObject(nint clsid, uint context, nint server, nint iid, nint instance);

    [LibraryImport(Ole32, EntryPoint = "CoTaskMemAlloc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CoTaskMemAlloc(nuint bytes);

    [LibraryImport(Ole32, EntryPoint = "CoTaskMemFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial void CoTaskMemFree(nint memory);

    [LibraryImport(Combase, EntryPoint = "RoActivateInstance")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int RoActivateInstance(nint classId, nint instance);

    [LibraryImport(Combase, EntryPoint = "RoGetActivationFactory")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int RoGetActivationFactory(nint classId, nint iid, nint factory);

    [LibraryImport(Combase, EntryPoint = "WindowsGetStringRawBuffer")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial char* WindowsGetStringRawBuffer(nint text, out uint length);
}
