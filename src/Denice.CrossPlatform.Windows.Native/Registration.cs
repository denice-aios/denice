// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// Registers the Windows native owners this assembly holds: the COM runtime, the wave-out replacements, the Win32 window
/// and the loaded-module patcher. Windows's <c>PlatformServices.Register</c> calls it.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IComRuntime>(_ => new ComRuntime());
        r.Shared<IWaveOutHooks>(_ => new WaveOutHooks());
        r.Shared<IWin32Window>(_ => new Win32Window());
        r.Shared<IImagePatcher>(_ => new WindowsImagePatcher());
    }
}
