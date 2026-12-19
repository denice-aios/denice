// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// The one definition of a type that HOLDS a native thing, read by the rules and by the build's types scan
/// (eng/located-types), which counts a field of such a type as a native handle. Native USE, a call into native code, is
/// <see cref="NativeInteropUse"/>: a call on <c>SKCanvas</c> is not native use, yet a field holding an <c>SKCanvas</c>
/// holds a native Skia object. A native-object type is:
/// <list type="bullet">
/// <item>a pointer, a function pointer, <c>nint</c> or <c>nuint</c>, or a <c>GCHandle</c>;</item>
/// <item>a COM type (<see cref="IsComType"/>);</item>
/// <item>a class that derives from a native library's object base: <c>SafeHandle</c> and <c>CriticalHandle</c>; <c>ComWrappers</c> (the runtime's
/// COM bridge); SkiaSharp's
/// <c>SKNativeObject</c> (every <c>SKObject</c>: <c>SKCanvas</c>, <c>SKPaint</c>, <c>SKPath</c>, <c>SKImage</c>,
/// <c>SKSurface</c>, <c>GRContext</c>...);</item>
/// <item>a native object of SharpGen, the runtime of the Vortice binding: every type that is <c>ICallbackable</c>, which
/// its COM objects (<c>CppObject</c>, <c>ComObject</c>, every Vortice class), its COM interfaces and its COM callbacks
/// (<c>CallbackBase</c>, a managed object handed to native code) all are;</item>
/// <item>a class that is, or derives from, an object class of the CEF binding (<see cref="NativeOwners.CefGlueNamespace"/>):
/// the binding has no common base, and the pointer each object keeps is private, which a compilation does not read from
/// a referenced assembly, so its object classes are known by their public shape: a proxy (<c>CefBrowser</c>,
/// <c>CefBrowserHost</c>, <c>CefFrame</c>...) is <c>IDisposable</c>, and a handler (<c>CefClient</c>,
/// <c>CefRenderHandler</c>...) is abstract. Its settings and value classes (<c>CefSettings</c>, <c>CefMainArgs</c>) are
/// neither.</item>
/// </list>
/// The libraries' value types (<c>SKColor</c>, <c>SKPoint</c>, <c>CefRect</c>...) are plain data and none of these.
/// </summary>
internal static class NativeObjectType
{
    // Every native object of SharpGen, the runtime of the Vortice binding, is ICallbackable: its COM objects (CppObject,
    // ComObject and every Vortice class), its COM interfaces (IMFByteStream...) and its COM callbacks (CallbackBase).
    private const string SharpGenRuntime = "SharpGen.Runtime";
    private const string SharpGenObject = "ICallbackable";

    private static readonly ImmutableArray<(string Namespace, string Name)> ObjectBases = ImmutableArray.Create(
        (KnownNamespaces.SystemRuntimeInteropServices, "SafeHandle"),
        (KnownNamespaces.SystemRuntimeInteropServices, "CriticalHandle"),
        (KnownNamespaces.SystemRuntimeInteropServices, "ComWrappers"),
        ("SkiaSharp", "SKNativeObject"));

    /// <summary>Gets a value indicating whether <paramref name="type"/> holds a native thing.</summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a native-object type.</returns>
    internal static bool Is(ITypeSymbol type)
    {
        if (IsRawHandle(type) || IsComType(type))
        {
            return true;
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        if (WellKnownType.Is(named, KnownNamespaces.SystemRuntimeInteropServices, "GCHandle")
            || WellKnownType.Is(named, SharpGenRuntime, SharpGenObject)
            || named.AllInterfaces.Any(contract => WellKnownType.Is(contract, SharpGenRuntime, SharpGenObject)))
        {
            return true;
        }

        for (INamedTypeSymbol? current = named; current is not null && current.TypeKind == TypeKind.Class; current = current.BaseType)
        {
            if (WellKnownType.IsAnyOf(current, ObjectBases) || IsCefObject(current))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is a COM type: one carrying <c>[ComImport]</c> or
    /// <c>[GeneratedComInterface]</c>.
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is a COM type.</returns>
    internal static bool IsComType(ITypeSymbol type) =>
        type.GetAttributes().Any(attribute =>
            WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "ComImportAttribute")
            || WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServicesMarshalling, "GeneratedComInterfaceAttribute"));

    private static bool IsRawHandle(ITypeSymbol type) =>
        type is IPointerTypeSymbol or IFunctionPointerTypeSymbol || type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    // A proxy of the CEF binding releases the CEF object it wraps through IDisposable; a handler is abstract, and each
    // instance of a class derived from it is backed by a CEF object the binding creates for it.
    private static bool IsCefObject(INamedTypeSymbol type) =>
        WellKnownType.IsInNamespace(type, NativeOwners.CefGlueNamespace)
        && (type.IsAbstract || type.AllInterfaces.Any(contract => contract.SpecialType == SpecialType.System_IDisposable));
}
