// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Registers the macOS native owners this assembly holds: the Objective-C runtime, Core Foundation, the Security framework's code-signature check, Core Media, native
/// memory copies, AudioToolbox, the loaded-image patcher, the AVSpeechSynthesizer hook, the Cocoa application, the
/// workspace's accessibility display options, the kernel's system values (sysctl), the file systems' configuration
/// (pathconf), the exit signal of a watched process (kqueue), the calling thread's pthread scheduling and the process's
/// latency-critical activity (NSProcessInfo); and its hardware adapters: the Metal GPU window and its renderer probe, and
/// the AVFoundation video writer with its pixel buffers and AAC input. Each hardware adapter keeps no per-window or
/// per-recording state: that is the plain state its callers keep (<see cref="MetalWindowState"/>,
/// <see cref="VideoWriterState"/>, <see cref="PixelBufferState"/>, <see cref="AudioInputState"/>). The macOS
/// <c>PlatformServices.Register</c> calls it; code gets each owner with <c>ServiceLookup.Get</c> where it uses it.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IObjectiveCRuntime>(_ => new ObjectiveCRuntime());
        r.Shared<ICoreFoundation>(_ => new CoreFoundation());
        r.Shared<ICodeSigning>(_ => new CodeSigning());
        r.Shared<ICoreMedia>(_ => new CoreMedia());
        r.Shared<INativeMemory>(_ => new NativeMemoryCopier());
        r.Shared<IAudioToolbox>(_ => new AudioToolbox());
        r.Shared<IImagePatcher>(_ => new MacImagePatcher());
        r.Shared<ISpeechSynthesizerHook>(_ => new SpeechSynthesizerHook());
        r.Shared<IAppKitApplication>(_ => new AppKitApplication());
        r.Shared<IAccessibilityDisplay>(_ => new AccessibilityDisplay());
        r.Shared<ISystemControl>(_ => new SystemControl());
        r.Shared<IPathConfiguration>(_ => new PathConfiguration());
        r.Shared<IProcessExits>(_ => new MacProcessExits());
        r.Shared<IThreadScheduling>(_ => new ThreadScheduling());
        r.Shared<IProcessActivity>(_ => new ProcessActivity());
        r.Shared<IMetalWindow>(_ => new MetalWindow());
        r.Shared<IMetalRendererProbe>(_ => new MetalRendererProbe());
        r.Shared<IVideoWriter>(_ => new VideoWriter());
        r.Shared<IPixelBuffer>(_ => new PixelBuffer());
        r.Shared<IAudioInput>(_ => new AudioInput());
    }
}
