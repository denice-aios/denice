// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// The proof's activation probe: libcef.dll's WinRT activations (RoActivateInstance, RoGetActivationFactory) are
/// counted by class, and MMDevAPI ordinal 17 is identified and, when it is ActivateAudioInterfaceAsync, its calls are
/// logged; every call then runs the real function unchanged. The replacements are <see cref="IComRuntime"/>'s and the
/// export lookups <see cref="IImagePatcher"/>'s (Denice.CrossPlatform.Windows.Native); this class is their probe.
/// </summary>
internal sealed class ActivationProof : IComActivationProbe
{
    private const string ActivateAudioInterface = "delay:mmdevapi.dll!#17";

    /// <summary>Initializes a new instance of the <see cref="ActivationProof"/> class.</summary>
    internal ActivationProof()
    {
    }

    /// <inheritdoc />
    public void OnWinRtActivation(string call, string className) => ServiceLookup.Get<IAudioTrace>().Count($"libcef {call} {className}");

    /// <inheritdoc />
    public void OnAudioInterfaceActivation(string device, in Guid iid)
    {
        ServiceLookup.Get<IAudioTrace>().Count($"libcef ActivateAudioInterfaceAsync {iid}");
        ServiceLookup.Get<IAudioTrace>().Note($"ActivateAudioInterfaceAsync {device} {iid} passed through (not redirected by the proof)");
    }

    /// <summary>Patches the probe into libcef.dll's import slots.</summary>
    /// <param name="cef">libcef.dll's import slots.</param>
    internal static void Install(PeImports cef)
    {
        WinRtActivationHooks hooks = ServiceLookup.Get<IComRuntime>().HookWinRtActivation(ServiceLookup.Get<IComActivationProbe>(), Ordinal17(cef));
        cef.PatchIfPresent("delay:api-ms-win-core-winrt-l1-1-0.dll!RoActivateInstance", hooks.ActivateInstance);
        cef.PatchIfPresent("delay:api-ms-win-core-winrt-l1-1-0.dll!RoGetActivationFactory", hooks.GetActivationFactory);
        if (hooks.ActivateAudioInterface != 0)
        {
            _ = cef.Patch(ActivateAudioInterface, hooks.ActivateAudioInterface);
        }
    }

    // MMDevAPI ordinal 17, logged with its export names; it is hooked only when it is ActivateAudioInterfaceAsync and
    // libcef.dll imports it.
    private static nint Ordinal17(PeImports cef)
    {
        IImagePatcher patcher = ServiceLookup.Get<IImagePatcher>();
        nint mmdevapi = patcher.LoadAudioEndpointModule();
        nint function = patcher.ResolveOrdinal(mmdevapi, 17);
        string identity = PeExports.NameAt(patcher.MappedImage(mmdevapi), mmdevapi, function);
        bool activate = function != 0 && patcher.ResolveExport(mmdevapi, "ActivateAudioInterfaceAsync") == function;
        ServiceLookup.Get<IAudioTrace>().Note($"MMDevAPI ordinal 17 = 0x{function:x}: export name '{identity}', equals ActivateAudioInterfaceAsync={activate}");
        return activate && cef.Slot(ActivateAudioInterface) != 0 ? function : 0;
    }
}
