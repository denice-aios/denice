// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>Separates desktop media interop from filesystem calls without exempting arbitrary native libraries.</summary>
internal static class DesktopNativeInterop
{
    private const string BrowserArea = ".Browser";

    /// <summary>Determines whether a native use belongs to a per-OS desktop capability.</summary>
    /// <param name="context">The operation context.</param>
    /// <param name="member">The invoked native member.</param>
    /// <param name="type">The native member's declaring type.</param>
    /// <returns>Whether the bounded desktop media exemption applies.</returns>
    internal static bool IsAllowed(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        // A hardware assembly (Denice.CrossPlatform.<OS>.Hardware) has its OS's desktop allowances: the capability areas
        // are its own namespaces (<assembly>.Desktop/.Browser/.Recording) and the library list is its OS's.
        string assembly = context.Compilation.AssemblyName ?? string.Empty;
        string? os = CrossPlatformBoundary.OperatingSystemOf(assembly);
        if (os is null)
        {
            return false;
        }

        string area = context.ContainingSymbol.ContainingNamespace.ToDisplayString();
        if (!string.Equals(area, assembly + ".Desktop", StringComparison.Ordinal)
            && !string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal)
            && !string.Equals(area, assembly + ".Recording", StringComparison.Ordinal))
        {
            return false;
        }

        if (NativeInteropUse.IsMarshalUse(type))
        {
            return member.Name is "ReadIntPtr" or "ReadInt32" or "PtrToStringUTF8" or "Copy" or "SizeOf"
                or "AllocHGlobal" or "FreeHGlobal"
                or "PtrToStructure" or "StructureToPtr" or "GetFunctionPointerForDelegate";
        }

        if (member is not IMethodSymbol method)
        {
            return false;
        }

        if (PInvoke.LibraryOf(method, out AttributeData? import) is not string library || import is null)
        {
            return false;
        }

        string entryPoint = EntryPointOf(method, import);

        // The browser-audio allowances belong to the per-OS library's Browser area only; audio is not hardware.
        if (!CrossPlatformBoundary.IsHardwareAssembly(assembly)
            && (IsBrowserAudioImport(area, assembly, library, entryPoint)
                || IsLinuxBrowserAudioImport(area, assembly, library, entryPoint)
                || IsAudioRedirectionProofImport(context, area, assembly, library, entryPoint)))
        {
            return true;
        }

        if (string.Equals(os, CrossPlatformBoundary.WindowsName, StringComparison.Ordinal))
        {
            return IsWindowsImport(assembly, library, entryPoint);
        }

        if (string.Equals(os, CrossPlatformBoundary.LinuxName, StringComparison.Ordinal))
        {
            return IsLinuxEntryPoint(library, entryPoint);
        }

        return string.Equals(os, CrossPlatformBoundary.MacOsName, StringComparison.Ordinal)
            && ((library is "/usr/lib/libSystem.B.dylib" && entryPoint is "memmove")
                || library is "/usr/lib/libobjc.A.dylib"
                || IsAppleFramework(library));
    }

    private static string EntryPointOf(IMethodSymbol method, AttributeData import)
    {
        foreach (var argument in import.NamedArguments)
        {
            if (argument.Key is "EntryPoint" && argument.Value.Value is string name)
            {
                return name;
            }
        }

        return method.Name;
    }

    // Browser-audio allowance: approved for the proof by document-0b78de34…; widened to the normal build by the browser audio
    // integration Tim requested, whose canonical amendment document-e8a1790a… (revision 48d44038…) is not yet delivered or
    // approved. Only the per-OS Browser area may import AudioToolbox, the dyld image walk and vm_protect, to redirect the
    // browser engine's audio output into the application's own mixer.
    // Windows: the normal-build allowance of production-audio-core (production-audio-amendment.md, approved 2026-11-28,
    // "Analyzer allowances become normal-build Browser allowances, name by name"): DENICE's own ole32 CoCreateInstance for
    // the device enumerator and SAPI voice, CoTaskMemAlloc for COM out parameters, and kernel32 VirtualProtect to rewrite
    // libcef.dll's import slots. GetModuleHandleW is already a Windows desktop entry point.
    private static bool IsBrowserAudioImport(string area, string assembly, string library, string entryPoint)
    {
        if (!string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(assembly, "Denice.CrossPlatform.Windows", StringComparison.Ordinal))
        {
            return (library is "ole32" && entryPoint is "CoCreateInstance" or "CoTaskMemAlloc")
                || (library is "kernel32" && entryPoint is "VirtualProtect");
        }

        return library is "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox"
            || (library is "/usr/lib/libSystem.B.dylib"
                && entryPoint is "_dyld_image_count" or "_dyld_get_image_name" or "_dyld_get_image_header" or "_dyld_get_image_vmaddr_slide" or "vm_protect");
    }

    // Linux browser-audio allowance: production-audio-core (production-audio-amendment.md, approved 2026-11-28: "Analyzer
    // allowances become normal-build Browser allowances, name by name"). Only the Linux Browser area may walk the loaded
    // images and rewrite libcef.so's import slots (dl_iterate_phdr, mprotect, getpagesize), read the wall clock libpulse
    // schedules its mainloop time events on (gettimeofday), and make DENICE's own mixer output calls into libpulse and
    // libasound; each entry point is named.
    private static bool IsLinuxBrowserAudioImport(string area, string assembly, string library, string entryPoint)
    {
        if (!string.Equals(assembly, "Denice.CrossPlatform.Linux", StringComparison.Ordinal)
            || !string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal))
        {
            return false;
        }

        return (library is "libc.so.6" && entryPoint is "dl_iterate_phdr" or "mprotect" or "getpagesize" or "gettimeofday")
            || (library is "libpulse.so.0" && entryPoint is "pa_threaded_mainloop_new" or "pa_threaded_mainloop_free"
                or "pa_threaded_mainloop_start" or "pa_threaded_mainloop_stop" or "pa_threaded_mainloop_lock"
                or "pa_threaded_mainloop_unlock" or "pa_threaded_mainloop_signal" or "pa_threaded_mainloop_get_api"
                or "pa_context_new" or "pa_context_set_state_callback" or "pa_context_connect" or "pa_context_get_state"
                or "pa_context_errno" or "pa_context_disconnect" or "pa_context_unref"
                or "pa_stream_new" or "pa_stream_set_state_callback" or "pa_stream_set_write_callback"
                or "pa_stream_connect_playback" or "pa_stream_get_state" or "pa_stream_begin_write" or "pa_stream_write"
                or "pa_stream_disconnect" or "pa_stream_unref")
            || (library is "libasound.so.2" && entryPoint is "snd_pcm_open" or "snd_pcm_set_params" or "snd_pcm_writei"
                or "snd_pcm_recover" or "snd_pcm_drop" or "snd_pcm_close");
    }

    // Browser-audio redirection proof allowance: approved with windows-linux-audio-proof.md ("the proof-scoped analyzer
    // allowances", remaining-decisions.md, Approved 2026-11-27). It applies only where the compile-selected proof symbol
    // DENICE_AUDIO_REDIRECTION_PROOF is defined, so normal builds keep the restriction, and only in the per-OS Browser area.
    private static bool IsAudioRedirectionProofImport(OperationAnalysisContext context, string area, string assembly, string library, string entryPoint)
    {
        if (!string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal)
            || !context.Operation.Syntax.SyntaxTree.Options.PreprocessorSymbolNames.Contains("DENICE_AUDIO_REDIRECTION_PROOF", StringComparer.Ordinal))
        {
            return false;
        }

        // Linux: what only the proof's private speech sink needs beyond the normal-build allowance above.
        if (string.Equals(assembly, "Denice.CrossPlatform.Linux", StringComparison.Ordinal))
        {
            return (library is "libc.so.6" && entryPoint is "setenv")
                || (library is "libpulse.so.0" && entryPoint is "pa_context_load_module" or "pa_context_unload_module"
                    or "pa_context_get_module_info_list" or "pa_stream_set_read_callback" or "pa_stream_connect_record"
                    or "pa_stream_peek" or "pa_stream_drop" or "pa_operation_get_state" or "pa_operation_unref");
        }

        // Windows: the proof's own diagnostics resolve MMDevAPI ordinal 17 by GetProcAddress; the rest is the normal-build
        // allowance above.
        return string.Equals(assembly, "Denice.CrossPlatform.Windows", StringComparison.Ordinal)
            && library is "kernel32" && entryPoint is "GetProcAddress";
    }

    // Windows: ANGLE's entry points belong to the hardware assembly alone, and the windowing, COM and DPI entry points to
    // the per-OS library alone.
    private static bool IsWindowsImport(string assembly, string library, string entryPoint) =>
        CrossPlatformBoundary.IsHardwareAssembly(assembly)
            ? library is "av_libglesv2" && IsAngleEntryPoint(entryPoint)
            : IsWindowsEntryPoint(library, entryPoint);

    private static bool IsWindowsEntryPoint(string library, string entryPoint) =>
        (library is "ole32" && entryPoint is "CoInitializeEx" or "CoUninitialize")
        || (library is "shcore" && entryPoint is "SetProcessDpiAwareness" or "GetProcessDpiAwareness")
        || (library is "kernel32" && entryPoint is "GetModuleHandleW")
        || (library is "user32" && entryPoint is "RegisterClassExW" or "CreateWindowExW" or "DefWindowProcW"
            or "DestroyWindow" or "ShowWindow" or "PeekMessageW" or "TranslateMessage" or "DispatchMessageW"
            or "GetClientRect" or "IsWindow" or "SetCapture" or "ReleaseCapture" or "TrackMouseEvent"
            or "ScreenToClient" or "SetWindowPos");

    private static bool IsAngleEntryPoint(string entryPoint) => entryPoint is "EGL_CreateDeviceANGLE" or "EGL_ReleaseDeviceANGLE" or "EGL_GetPlatformDisplayEXT"
        or "EGL_Initialize" or "EGL_Terminate" or "EGL_BindAPI" or "EGL_ChooseConfig"
        or "EGL_CreateContext" or "EGL_DestroyContext" or "EGL_CreatePbufferSurface"
        or "EGL_CreatePbufferFromClientBuffer" or "EGL_CreateImageKHR" or "EGL_DestroyImageKHR" or "glGenTextures" or "glDeleteTextures"
        or "glBindTexture" or "glTexParameteri" or "glEGLImageTargetTexture2DOES" or "glFinish" or "glGetError"
        or "EGL_CreateWindowSurface" or "EGL_SwapBuffers" or "EGL_DestroySurface" or "EGL_MakeCurrent" or "EGL_GetError" or "EGL_GetProcAddress";

    private static bool IsLinuxEntryPoint(string library, string entryPoint) =>
        IsLinuxMediaEntryPoint(library, entryPoint)
        || (library is "libEGL.so.1" && entryPoint is "eglGetDisplay"
            or "eglInitialize"
            or "eglTerminate"
            or "eglBindAPI"
            or "eglChooseConfig"
            or "eglGetConfigAttrib"
            or "eglCreateContext"
            or "eglDestroyContext"
            or "eglCreateWindowSurface"
            or "eglDestroySurface"
            or "eglMakeCurrent"
            or "eglSwapBuffers"
            or "eglGetError"
            or "eglQueryString"
            or "eglGetProcAddress")
        || (library is "libGLESv2.so.2" && entryPoint is "glGetString"
            or "glGetError"
            or "glGenTextures"
            or "glDeleteTextures"
            or "glBindTexture"
            or "glTexParameteri"
            or "glFinish" or "glGetIntegerv" or "glGetStringi" or "glTexStorage2D")
        || (library is "libX11.so.6" && entryPoint is "XOpenDisplay"
            or "XCloseDisplay"
            or "XRootWindow"
            or "XGetVisualInfo"
            or "XFree"
            or "XCreateColormap"
            or "XFreeColormap"
            or "XCreateWindow"
            or "XDestroyWindow"
            or "XMapWindow"
            or "XStoreName"
            or "XInternAtom"
            or "XSetWMProtocols"
            or "XPending"
            or "XNextEvent"
            or "XFlush" or "XSetErrorHandler" or "XSync");

    private static bool IsLinuxMediaEntryPoint(string library, string entryPoint) =>
        (library is "libgstreamer-1.0.so.0" && entryPoint is "gst_init_check" or "gst_registry_fork_set_enabled"
            or "gst_registry_get" or "gst_registry_scan_path" or "gst_element_factory_find" or "gst_object_unref"
            or "gst_plugin_feature_load" or "gst_plugin_feature_get_plugin" or "gst_plugin_get_filename" or "gst_element_factory_create"
            or "gst_registry_get_feature_list_by_plugin" or "gst_plugin_feature_list_free" or "gst_element_factory_get_type"
            or "gst_object_get_name" or "gst_caps_from_string" or "gst_element_factory_can_sink_all_caps" or "gst_element_factory_can_src_any_caps"
            or "gst_mini_object_unref" or "gst_object_ref_sink" or "gst_element_set_context" or "gst_query_new_context"
            or "gst_element_query" or "gst_query_parse_context" or "gst_context_get_structure" or "gst_structure_get_value"
            or "gst_pipeline_new" or "gst_bin_add" or "gst_element_link" or "gst_element_set_state" or "gst_element_get_state"
            or "gst_element_get_bus" or "gst_bus_timed_pop_filtered" or "gst_message_parse_error" or "gst_buffer_new" or "gst_buffer_append_memory"
            or "gst_buffer_new_allocate" or "gst_buffer_fill")
        || (library is "libgstapp-1.0.so.0" && entryPoint is "gst_app_src_set_caps" or "gst_app_src_get_current_level_buffers"
            or "gst_app_src_push_buffer" or "gst_app_src_end_of_stream")
        || (library is "libgstgl-1.0.so.0" && entryPoint is "gst_gl_display_egl_new_with_egl_display"
            or "gst_gl_display_filter_gl_api" or "gst_gl_context_new_wrapped" or "gst_gl_context_activate" or "gst_gl_context_fill_info"
            or "gst_gl_context_new" or "gst_gl_context_create" or "gst_gl_context_can_share")
        || (library is "libglib-2.0.so.0" && entryPoint is "g_error_free" or "g_free")
        || (library is "libgstcuda-1.0.so.0" && entryPoint is "gst_cuda_context_new" or "gst_cuda_context_push" or "gst_cuda_context_pop"
            or "gst_cuda_context_get_handle" or "gst_cuda_load_library" or "gst_cuda_allocator_alloc_wrapped" or "gst_context_new_cuda_context")
        || (library is "libgobject-2.0.so.0" && entryPoint is "g_type_check_instance_is_a" or "g_object_class_find_property"
            or "g_value_init" or "g_value_unset" or "g_object_get_property" or "g_value_get_uint" or "g_value_get_object"
            or "g_type_fundamental" or "g_object_set_property" or "g_value_set_int" or "g_value_set_uint" or "g_value_set_uint64"
            or "g_value_set_boolean" or "g_value_set_enum" or "g_param_value_validate" or "g_param_values_cmp")
        || (library is "libgstvideo-1.0.so.0" && entryPoint is "gst_video_info_new" or "gst_video_info_free"
            or "gst_video_info_set_format" or "gst_video_format_from_string")
        || (library is "libcuda.so.1" && entryPoint is "cuInit" or "cuGLGetDevices" or "cuGraphicsGLRegisterImage"
            or "cuGraphicsMapResources" or "cuGraphicsSubResourceGetMappedArray" or "cuMemcpy2D_v2" or "cuMemcpy2DUnaligned_v2"
            or "cuGraphicsUnmapResources" or "cuGraphicsUnregisterResource" or "cuMemAlloc_v2" or "cuMemFree_v2" or "cuCtxSynchronize");

    private static bool IsAppleFramework(string library)
    {
        const string root = "/System/Library/Frameworks/";
        if (!library.StartsWith(root, StringComparison.Ordinal))
        {
            return false;
        }

        string framework = library.Substring(root.Length);
        return framework is "AppKit.framework/AppKit" or "Foundation.framework/Foundation"
            or "QuartzCore.framework/QuartzCore" or "Metal.framework/Metal"
            or "CoreGraphics.framework/CoreGraphics" or "IOSurface.framework/IOSurface"
            or "AVFoundation.framework/AVFoundation" or "CoreMedia.framework/CoreMedia"
            or "CoreVideo.framework/CoreVideo" or "CoreFoundation.framework/CoreFoundation";
    }
}
