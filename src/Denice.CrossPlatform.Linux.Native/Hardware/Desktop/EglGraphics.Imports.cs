// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>The libEGL.so.1 imports, private members of their owner (the native owner table: libEGL belongs to IEglGraphics).</summary>
internal sealed partial class EglGraphics
{
    /// <summary>Invokes eglGetDisplay.</summary>
    /// <param name="display">The native display argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetDisplay")]
    private static partial nint EglGetDisplay(nint display);

    /// <summary>Invokes eglInitialize.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="major">The native major argument.</param>
    /// <param name="minor">The native minor argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglInitialize")]
    private static partial int EglInitialize(nint display, out int major, out int minor);

    /// <summary>Invokes eglTerminate.</summary>
    /// <param name="display">The native display argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglTerminate")]
    private static partial int EglTerminate(nint display);

    /// <summary>Invokes eglBindAPI.</summary>
    /// <param name="api">The native api argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglBindAPI")]
    private static partial int EglBindApi(int api);

    /// <summary>Invokes eglChooseConfig.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="attributes">The native attributes argument.</param>
    /// <param name="config">The native config argument.</param>
    /// <param name="size">The native size argument.</param>
    /// <param name="count">The native count argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglChooseConfig")]
    private static partial int EglChooseConfig(nint display, [In] int[] attributes, out nint config, int size, out int count);

    /// <summary>Invokes eglGetConfigAttrib.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="config">The native config argument.</param>
    /// <param name="attribute">The native attribute argument.</param>
    /// <param name="value">The native value argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetConfigAttrib")]
    private static partial int EglGetConfigAttribute(nint display, nint config, int attribute, out int value);

    /// <summary>Invokes eglCreateContext.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="config">The native config argument.</param>
    /// <param name="shared">The native shared argument.</param>
    /// <param name="attributes">The native attributes argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglCreateContext")]
    private static partial nint EglCreateContext(nint display, nint config, nint shared, [In] int[] attributes);

    /// <summary>Invokes eglDestroyContext.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="context">The native context argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglDestroyContext")]
    private static partial int EglDestroyContext(nint display, nint context);

    /// <summary>Invokes eglCreateWindowSurface.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="config">The native config argument.</param>
    /// <param name="window">The native window argument.</param>
    /// <param name="attributes">The native attributes argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglCreateWindowSurface")]
    private static partial nint EglCreateWindowSurface(nint display, nint config, nuint window, [In] int[] attributes);

    /// <summary>Invokes eglCreatePbufferSurface.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="config">The native config argument.</param>
    /// <param name="attributes">The native attributes argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglCreatePbufferSurface")]
    private static partial nint EglCreatePbufferSurface(nint display, nint config, [In] int[] attributes);

    /// <summary>Invokes eglDestroySurface.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="surface">The native surface argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglDestroySurface")]
    private static partial int EglDestroySurface(nint display, nint surface);

    /// <summary>Invokes eglMakeCurrent.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="draw">The native draw argument.</param>
    /// <param name="read">The native read argument.</param>
    /// <param name="context">The native context argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglMakeCurrent")]
    private static partial int EglMakeCurrent(nint display, nint draw, nint read, nint context);

    /// <summary>Invokes eglSwapBuffers.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="surface">The native surface argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglSwapBuffers")]
    private static partial int EglSwapBuffers(nint display, nint surface);

    /// <summary>Invokes eglGetError.</summary>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetError")]
    private static partial int EglGetError();

    /// <summary>Invokes eglQueryString.</summary>
    /// <param name="display">The native display argument.</param>
    /// <param name="name">The native name argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglQueryString")]
    private static partial nint EglQueryString(nint display, int name);

    /// <summary>Invokes eglGetProcAddress.</summary>
    /// <param name="name">The native name argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libEGL.so.1", EntryPoint = "eglGetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint EglGetProcAddress(string name);
}
