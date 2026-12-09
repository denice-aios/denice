// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Registers the macOS native owners this assembly holds: the Objective-C runtime, Core Foundation, Core Media, native
/// memory copies, AudioToolbox, the loaded-image patcher, the AVSpeechSynthesizer hook, the Cocoa application and the
/// workspace's accessibility display options. The
/// macOS <c>PlatformServices.Register</c> calls it; code gets each owner with <c>ServiceLookup.Get</c> where it uses it.
/// </summary>
internal static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IObjectiveCRuntime>(_ => new ObjectiveCRuntime());
        r.Shared<ICoreFoundation>(_ => new CoreFoundation());
        r.Shared<ICoreMedia>(_ => new CoreMedia());
        r.Shared<INativeMemory>(_ => new NativeMemoryCopier());
        r.Shared<IAudioToolbox>(_ => new AudioToolbox());
        r.Shared<IImagePatcher>(_ => new MacImagePatcher());
        r.Shared<ISpeechSynthesizerHook>(_ => new SpeechSynthesizerHook());
        r.Shared<IAppKitApplication>(_ => new AppKitApplication());
        r.Shared<IAccessibilityDisplay>(_ => new AccessibilityDisplay());
    }
}
