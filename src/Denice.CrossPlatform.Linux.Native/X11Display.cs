// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IX11Display"/> adapter: the single owner of <c>libX11</c> in the native owner table. Its
/// <c>LibraryImport</c> declarations are its own private members. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out by the lookup as its interface.
/// </summary>
internal sealed unsafe partial class X11Display : IX11Display
{
    private const string Library = "libX11.so.6";
    private const nint VisualIdMask = 1;
    private const uint InputOutput = 1;
    private const nuint AtomType = 4;
    private const int ReplaceProperty = 0;
    private const nuint AnyPropertyType = 0;
    private const nint MaxPropertyLongs = 0x40000;

    // The native callback slots (Tim's "strict"): written by BeginErrorCapture and EndErrorCapture, and read only inside
    // the [UnmanagedCallersOnly] OnError handler, which Xlib calls on the thread that made the failing request.
    private static IX11ErrorTarget? errorTarget;
    private static nint earlierErrorHandler;

    // The capture's own record of what to restore, so EndErrorCapture never reads the slots.
    private readonly Lock _captureGate = new();
    private bool _capturing;
    private nint _restoreHandler;

    /// <summary>Initializes a new instance of the <see cref="X11Display"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal X11Display()
    {
    }

    /// <inheritdoc />
    public nint OpenDefaultDisplay() => XInitThreads() != 0 ? XOpenDisplay(0) : 0;

    /// <inheritdoc />
    public int CloseDisplay(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XCloseDisplay(display);
    }

    /// <inheritdoc />
    public nuint RootWindow(nint display, int screen)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XRootWindow(display, screen);
    }

    /// <inheritdoc />
    public X11VisualInfo FindVisual(nint display, int visualId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        var template = new X11VisualInfo { Id = (nuint)(uint)visualId };
        nint found = XGetVisualInfo(display, VisualIdMask, ref template, out int count);
        if (found == 0)
        {
            throw new InvalidOperationException("X11 did not provide the EGL configuration's visual.");
        }

        try
        {
            if (count != 1)
            {
                throw new InvalidOperationException("The EGL native visual did not resolve uniquely.");
            }

            return Marshal.PtrToStructure<X11VisualInfo>(found);
        }
        finally
        {
            _ = XFree(found);
        }
    }

    /// <inheritdoc />
    public nuint CreateColormap(nint display, nuint window, nint visual)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XCreateColormap(display, window, visual, 0);
    }

    /// <inheritdoc />
    public int FreeColormap(nint display, nuint colormap)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XFreeColormap(display, colormap);
    }

    /// <inheritdoc />
    public nuint CreateWindow(nint display, nuint parent, in X11VisualInfo visual, uint width, uint height, nuint valueMask, in X11WindowAttributes attributes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XCreateWindow(display, parent, 0, 0, width, height, 0, visual.Depth, InputOutput, visual.Visual, valueMask, in attributes);
    }

    /// <inheritdoc />
    public int DestroyWindow(nint display, nuint window)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XDestroyWindow(display, window);
    }

    /// <inheritdoc />
    public int MapWindow(nint display, nuint window)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XMapWindow(display, window);
    }

    /// <inheritdoc />
    public int StoreName(nint display, nuint window, string name)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XStoreName(display, window, name);
    }

    /// <inheritdoc />
    public nuint InternAtom(nint display, string name)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XInternAtom(display, name, 0);
    }

    /// <inheritdoc />
    public int SetMaximized(nint display, nuint window)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        ReadOnlySpan<nuint> states = [XInternAtom(display, "_NET_WM_STATE_MAXIMIZED_VERT", 0), XInternAtom(display, "_NET_WM_STATE_MAXIMIZED_HORZ", 0)];
        return XChangeProperty(display, window, XInternAtom(display, "_NET_WM_STATE", 0), AtomType, 32, ReplaceProperty, in states[0], states.Length);
    }

    /// <inheritdoc />
    public int SetProtocol(nint display, nuint window, nuint protocol)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XSetWMProtocols(display, window, ref protocol, 1);
    }

    /// <inheritdoc />
    public int DefaultScreen(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XDefaultScreen(display);
    }

    /// <inheritdoc />
    public nuint SelectionOwner(nint display, nuint selection)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XGetSelectionOwner(display, selection);
    }

    /// <inheritdoc />
    public int SelectInput(nint display, nuint window, nint mask)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XSelectInput(display, window, mask);
    }

    /// <inheritdoc />
    public byte[]? ReadProperty(nint display, nuint window, nuint property)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        if (XGetWindowProperty(display, window, property, 0, MaxPropertyLongs, 0, AnyPropertyType, out _, out int format, out nuint count, out _, out nint data) != 0)
        {
            return null;
        }

        try
        {
            return data == 0 || format != 8 ? null : new ReadOnlySpan<byte>((void*)data, checked((int)count)).ToArray();
        }
        finally
        {
            if (data != 0)
            {
                _ = XFree(data);
            }
        }
    }

    /// <inheritdoc />
    public int GrabServer(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XGrabServer(display);
    }

    /// <inheritdoc />
    public int UngrabServer(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XUngrabServer(display);
    }

    /// <inheritdoc />
    public int Pending(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XPending(display);
    }

    /// <inheritdoc />
    public X11Event NextEvent(nint display)
    {
        _ = XNextEvent(display, out X11Event value);
        return value;
    }

    /// <inheritdoc />
    public int Flush(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XFlush(display);
    }

    /// <inheritdoc />
    public void BeginErrorCapture(IX11ErrorTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_captureGate)
        {
            if (_capturing)
            {
                throw new InvalidOperationException("An X11 error capture is already installed.");
            }

            // The target is in place before the handler can be called. Xlib reports its own default handler as the
            // earlier one when none was installed, so the restore always hands a real handler back.
            Volatile.Write(ref errorTarget, target);
            _restoreHandler = XSetErrorHandler((nint)(delegate* unmanaged<nint, byte*, int>)&OnError);
            Volatile.Write(ref earlierErrorHandler, _restoreHandler);
            _capturing = true;
        }
    }

    /// <inheritdoc />
    public void EndErrorCapture()
    {
        lock (_captureGate)
        {
            if (!_capturing)
            {
                return;
            }

            _ = XSetErrorHandler(_restoreHandler);
            _restoreHandler = 0;
            Volatile.Write(ref earlierErrorHandler, 0);
            Volatile.Write(ref errorTarget, null);
            _capturing = false;
        }
    }

    /// <inheritdoc />
    public int Sync(nint display)
    {
        ArgumentOutOfRangeException.ThrowIfZero(display);
        return XSync(display, 0);
    }

    [LibraryImport(Library, EntryPoint = "XInitThreads")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XInitThreads();

    [LibraryImport(Library, EntryPoint = "XOpenDisplay")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport(Library, EntryPoint = "XCloseDisplay")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(Library, EntryPoint = "XRootWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint XRootWindow(nint display, int screen);

    [LibraryImport(Library, EntryPoint = "XGetVisualInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint XGetVisualInfo(nint display, nint mask, ref X11VisualInfo template, out int count);

    [LibraryImport(Library, EntryPoint = "XFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XFree(nint data);

    [LibraryImport(Library, EntryPoint = "XCreateColormap")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint XCreateColormap(nint display, nuint window, nint visual, int allocate);

    [LibraryImport(Library, EntryPoint = "XFreeColormap")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XFreeColormap(nint display, nuint colormap);

    [LibraryImport(Library, EntryPoint = "XCreateWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint XCreateWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, int depth, uint windowClass, nint visual, nuint valueMask, in X11WindowAttributes attributes);

    [LibraryImport(Library, EntryPoint = "XDestroyWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XDestroyWindow(nint display, nuint window);

    [LibraryImport(Library, EntryPoint = "XMapWindow")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XMapWindow(nint display, nuint window);

    [LibraryImport(Library, EntryPoint = "XStoreName", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XStoreName(nint display, nuint window, string name);

    [LibraryImport(Library, EntryPoint = "XInternAtom", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint XInternAtom(nint display, string name, int onlyIfExists);

    [LibraryImport(Library, EntryPoint = "XChangeProperty")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, in nuint data, int count);

    [LibraryImport(Library, EntryPoint = "XSetWMProtocols")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XSetWMProtocols(nint display, nuint window, ref nuint protocols, int count);

    [LibraryImport(Library, EntryPoint = "XDefaultScreen")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XDefaultScreen(nint display);

    [LibraryImport(Library, EntryPoint = "XGetSelectionOwner")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint XGetSelectionOwner(nint display, nuint selection);

    [LibraryImport(Library, EntryPoint = "XSelectInput")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XSelectInput(nint display, nuint window, nint mask);

    [LibraryImport(Library, EntryPoint = "XGetWindowProperty")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint requestedType, out nuint actualType, out int actualFormat, out nuint items, out nuint bytesAfter, out nint data);

    [LibraryImport(Library, EntryPoint = "XGrabServer")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XGrabServer(nint display);

    [LibraryImport(Library, EntryPoint = "XUngrabServer")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XUngrabServer(nint display);

    [LibraryImport(Library, EntryPoint = "XPending")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XPending(nint display);

    [LibraryImport(Library, EntryPoint = "XNextEvent")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XNextEvent(nint display, out X11Event value);

    [LibraryImport(Library, EntryPoint = "XFlush")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XFlush(nint display);

    [UnmanagedCallersOnly]
    private static int OnError(nint display, byte* error)
    {
        // XErrorEvent: type, display, resource ID and serial, then error_code (32). The error is data: the target decides.
        if (Volatile.Read(ref errorTarget) is { } target && target.OnError(display, error[32]))
        {
            return 0;
        }

        nint earlier = Volatile.Read(ref earlierErrorHandler);
        return earlier != 0 ? ((delegate* unmanaged<nint, byte*, int>)earlier)(display, error) : 0;
    }

    [LibraryImport(Library, EntryPoint = "XSetErrorHandler")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint XSetErrorHandler(nint handler);

    [LibraryImport(Library, EntryPoint = "XSync")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int XSync(nint display, int discard);
}
