// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The desktop windows' procedure target: before each window it registers the class (a registered class is process-owned,
/// so a later registration finds it), each window it creates carries it as its own target
/// (<see cref="IWin32Window.CreateWindow"/>), and it routes each message to the open window it belongs to. All of it runs on
/// the desktop's UI thread, which creates the windows and pumps their messages.
/// </summary>
internal sealed class WindowProcedure : IWindowProcedureTarget
{
    /// <summary>The desktop window class's name.</summary>
    internal const string ClassName = "DeniceGpuDesktop";

    private readonly Dictionary<nint, WindowsWindow> _windows = [];

    /// <summary>Initializes a new instance of the <see cref="WindowProcedure"/> class.</summary>
    internal WindowProcedure()
    {
    }

    /// <inheritdoc />
    public bool Handle(nint window, uint message, nuint wParam, nint lParam) =>
        _windows.TryGetValue(window, out WindowsWindow? owner) && owner.HandleMessage(message, wParam, lParam);

    /// <summary>
    /// Registers the desktop window class before each window is created. The class is the process's: the first
    /// registration in the process makes it, and each later one (this procedure's next window, or another procedure's,
    /// such as a test layer's freshly registered platform) finds it registered.
    /// </summary>
    /// <param name="instance">The module that owns the class.</param>
    internal static void EnsureClassRegistered(nint instance)
    {
        if (ServiceLookup.Get<IWin32Window>().RegisterClass(ClassName, instance) == 0)
        {
            throw new InvalidOperationException("Win32 could not register the desktop window class.");
        }
    }

    /// <summary>Routes a new window's messages to its owner.</summary>
    /// <param name="handle">The window.</param>
    /// <param name="window">Its owner.</param>
    internal void Add(nint handle, WindowsWindow window) => _windows.Add(handle, window);

    /// <summary>Stops routing a destroyed window's messages.</summary>
    /// <param name="handle">The window.</param>
    internal void Remove(nint handle) => _windows.Remove(handle);
}
