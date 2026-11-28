// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Redirection proof build only (DeniceAudioRedirectionProof): logging pass-throughs for libcef.dll's RoActivateInstance
/// and RoGetActivationFactory, which decide whether any audio or speech uses WinRT, and the identification of MMDevAPI
/// ordinal 17 (logged, wrapped only if it is ActivateAudioInterfaceAsync, and passed through). Normal builds do not compile
/// this file.
/// </summary>
internal static unsafe partial class WindowsAudioRedirection
{
    private static nint realRoActivateInstance;
    private static nint realRoGetActivationFactory;
    private static nint realActivateAudioInterfaceAsync;
    private static nint stringBuffer;

    static partial void InstallDiagnostics(PeImports cef)
    {
        nint combase = NativeLibrary.Load("combase.dll");
        realRoActivateInstance = NativeLibrary.GetExport(combase, "RoActivateInstance");
        realRoGetActivationFactory = NativeLibrary.GetExport(combase, "RoGetActivationFactory");
        stringBuffer = NativeLibrary.GetExport(combase, "WindowsGetStringRawBuffer");
        PatchIfPresent(cef, "delay:api-ms-win-core-winrt-l1-1-0.dll!RoActivateInstance", (nint)(delegate* unmanaged<nint, nint*, int>)&RoActivateInstance);
        PatchIfPresent(cef, "delay:api-ms-win-core-winrt-l1-1-0.dll!RoGetActivationFactory", (nint)(delegate* unmanaged<nint, Guid*, nint*, int>)&RoGetActivationFactory);
        IdentifyOrdinal17(cef);
    }

    private static void IdentifyOrdinal17(PeImports cef)
    {
        nint mmdevapi = NativeLibrary.Load("mmdevapi.dll");
        nint function = GetProcAddress(mmdevapi, 17);
        string identity = PeExports.NameAt(mmdevapi, function);
        bool activate = NativeLibrary.TryGetExport(mmdevapi, "ActivateAudioInterfaceAsync", out nint named) && named == function;
        RedirectionDiagnostics.Note($"MMDevAPI ordinal 17 = 0x{function:x}: export name '{identity}', equals ActivateAudioInterfaceAsync={activate}");
        if (activate && cef.Slot("delay:mmdevapi.dll!#17") != 0)
        {
            realActivateAudioInterfaceAsync = function;
            _ = cef.Patch("delay:mmdevapi.dll!#17", (nint)(delegate* unmanaged<nint, Guid*, nint, nint, nint*, int>)&ActivateAudioInterfaceAsync);
        }
    }

    private static string ClassName(nint name)
    {
        uint length = 0;
        char* text = ((delegate* unmanaged<nint, uint*, char*>)stringBuffer)(name, &length);
        return text == null ? string.Empty : new string(text, 0, (int)length);
    }

    [UnmanagedCallersOnly]
    private static int RoActivateInstance(nint classId, nint* instance)
    {
        RedirectionDiagnostics.Count("libcef RoActivateInstance " + ClassName(classId));
        return ((delegate* unmanaged<nint, nint*, int>)realRoActivateInstance)(classId, instance);
    }

    [UnmanagedCallersOnly]
    private static int RoGetActivationFactory(nint classId, Guid* iid, nint* factory)
    {
        RedirectionDiagnostics.Count("libcef RoGetActivationFactory " + ClassName(classId));
        return ((delegate* unmanaged<nint, Guid*, nint*, int>)realRoGetActivationFactory)(classId, iid, factory);
    }

    [UnmanagedCallersOnly]
    private static int ActivateAudioInterfaceAsync(nint path, Guid* iid, nint parameters, nint handler, nint* operation)
    {
        string device = path == 0 ? string.Empty : new string((char*)path);
        RedirectionDiagnostics.Count("libcef ActivateAudioInterfaceAsync " + *iid);
        RedirectionDiagnostics.Note($"ActivateAudioInterfaceAsync {device} {*iid} passed through (not redirected by the proof)");
        return ((delegate* unmanaged<nint, Guid*, nint, nint, nint*, int>)realActivateAudioInterfaceAsync)(path, iid, parameters, handler, operation);
    }

    [LibraryImport("kernel32", EntryPoint = "GetProcAddress")]
    private static partial nint GetProcAddress(nint module, nint ordinal);
}
