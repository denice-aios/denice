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
        // Only the per-OS libraries (and the shared .Posix one) hold these lists; a .Hardware or .Native assembly inherits
        // none of them; its native code is confined by the native owner table instead (NativeOwnerRollout).
        string assembly = context.Compilation.AssemblyName ?? string.Empty;
        if (!CrossPlatformBoundary.IsOsLibrary(assembly))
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
            return member.Name is "ReadIntPtr" or "ReadInt32" or "PtrToStringUTF8" or "Copy"
                or "AllocHGlobal" or "FreeHGlobal";
        }

        if (member is not IMethodSymbol method)
        {
            return false;
        }

        if (PInvoke.LibraryOf(method, out AttributeData? import) is not string library || import is null)
        {
            return false;
        }

        string entryPoint = PInvoke.EntryPointOf(method, import);

        // Every other per-OS import has its owner in the native owner table (NativeOwners), except the macOS audio
        // diagnostics log line, which moves with the diagnostics probe (step 11).
        return IsBrowserAudioImport(area, assembly, library, entryPoint)
            || IsLinuxBrowserAudioImport(area, assembly, library, entryPoint)
            || IsAudioRedirectionProofImport(context, area, assembly, library, entryPoint)
            || (string.Equals(assembly, CrossPlatformBoundary.MacOsName, StringComparison.Ordinal)
                && library is "/System/Library/Frameworks/Foundation.framework/Foundation" && entryPoint is "NSLog");
    }

    // Browser-audio allowance: approved for the proof by document-0b78de34…; widened to the normal build by the browser audio
    // integration Tim requested, whose canonical amendment document-e8a1790a… (revision 48d44038…) is not yet delivered or
    // approved. Only the per-OS Browser area may import AudioToolbox, the dyld image walk and vm_protect, to redirect the
    // browser engine's audio output into the application's own mixer.
    // Windows: the normal-build allowance of production-audio-core (production-audio-amendment.md, approved 2026-11-28,
    // "Analyzer allowances become normal-build Browser allowances, name by name"): kernel32 VirtualProtect to rewrite
    // libcef.dll's import slots. DENICE's own ole32 calls are IComRuntime's and GetModuleHandleW is IImagePatcher's
    // (Denice.CrossPlatform.Windows.Native).
    private static bool IsBrowserAudioImport(string area, string assembly, string library, string entryPoint)
    {
        if (!string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(assembly, "Denice.CrossPlatform.Windows", StringComparison.Ordinal))
        {
            return library is "kernel32" && entryPoint is "VirtualProtect";
        }

        return library is "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox"
            || (library is "/usr/lib/libSystem.B.dylib"
                && entryPoint is "_dyld_image_count" or "_dyld_get_image_name" or "_dyld_get_image_header" or "_dyld_get_image_vmaddr_slide" or "vm_protect");
    }

    // Linux browser-audio allowance: production-audio-core (production-audio-amendment.md, approved 2026-11-28: "Analyzer
    // allowances become normal-build Browser allowances, name by name"). Only the Linux Browser area may walk the loaded
    // images and rewrite libcef.so's import slots (dl_iterate_phdr, mprotect, getpagesize); each entry point is named.
    // DENICE's own libpulse and libasound calls and the gettimeofday clock are IPulseAudio's and IAlsaPcm's
    // (Denice.CrossPlatform.Linux.Native).
    private static bool IsLinuxBrowserAudioImport(string area, string assembly, string library, string entryPoint)
    {
        if (!string.Equals(assembly, "Denice.CrossPlatform.Linux", StringComparison.Ordinal)
            || !string.Equals(area, assembly + BrowserArea, StringComparison.Ordinal))
        {
            return false;
        }

        return library is "libc.so.6" && entryPoint is "dl_iterate_phdr" or "mprotect" or "getpagesize";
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
}
