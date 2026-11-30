// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Installs the Windows browser-audio redirection after CefRuntime.Load and before CefRuntime.Initialize by patching
/// libcef.dll's own import slots (windows-linux-audio-proof.md, Windows interception boundary; production-audio-core):
/// the delay-load CoCreateInstance (MMDeviceEnumerator → <see cref="RedirectingEnumerator"/>; SpVoice → the real voice
/// after ISpVoice::SetOutput to a <see cref="SapiOutputStream"/>), a guard on CoGetClassObject for those two classes, and
/// the WINMM wave-out imports (<see cref="WaveOutRedirection"/>). The replacements are the native owners'
/// (<see cref="IComRuntime.HookActivation"/>, <see cref="IWaveOutHooks"/>); this class is their pointer-free target. The real
/// functions are DENICE's own, never the slots' previous values, which may be unresolved delay-load thunks. A redirection
/// probe (<see cref="Probe"/>, none in production) sees the installed slots, supplies the endpoints and observes each
/// redirected client.
/// </summary>
internal static class WindowsAudioRedirection
{
    /// <summary>CLSID_MMDeviceEnumerator.</summary>
    internal static readonly Guid DeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>CLSID_SpVoice.</summary>
    internal static readonly Guid SpVoice = new("96749377-3391-11D2-9EE3-00C04F797396");

    private static readonly Guid SpVoiceInterface = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
    private static readonly IComRuntime Com = ComNative.Com;
    private static RedirectionContext? installed;

    /// <summary>Gets or sets the redirection probe: <see cref="WindowsRedirectionProbe.None"/> unless a proof run installs one
    /// before <see cref="Install"/>.</summary>
    internal static IWindowsRedirectionProbe Probe { get; set; } = WindowsRedirectionProbe.None;

    /// <summary>Patches libcef.dll's audio import slots, once per process.</summary>
    /// <param name="target">The started mixer core.</param>
    /// <param name="time">The injected clock.</param>
    internal static void Install(MixerCore target, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(time);
        if (installed is not null)
        {
            throw new InvalidOperationException("Browser audio redirection is already installed in this process.");
        }

        var context = new RedirectionContext(target, time);
        installed = context;
        WasapiRedirectedClient.Mixer = target;
        PeImports cef = PeImports.Find("libcef.dll");
        AudioTrace.Note($"libcef.dll at 0x{cef.Module:x}, size 0x{cef.Size:x}, {cef.Keys.Count()} import slots");
        ComActivationHooks activation = Com.HookActivation(new Activation(context));
        _ = cef.Patch("delay:ole32.dll!CoCreateInstance", activation.CreateInstance);
        _ = cef.Patch("delay:ole32.dll!CoGetClassObject", activation.GetClassObject);
        Probe.OnInstalled(cef);
        foreach (KeyValuePair<string, nint> wave in WaveOutHooks.Shared.Hook(new WaveOutRedirection(context)))
        {
            cef.PatchIfPresent("winmm.dll!" + wave.Key, wave.Value);
        }
    }

    /// <summary>
    /// libcef.dll's CoCreateInstance: MMDeviceEnumerator becomes a DENICE enumerator over the real one, SpVoice speaks
    /// into the mixer, and every other class is created by DENICE's own CoCreateInstance unchanged.
    /// </summary>
    /// <param name="context">The mixer and clock the redirected objects use.</param>
    /// <param name="clsid">The class.</param>
    /// <param name="outer">The aggregating object.</param>
    /// <param name="classContext">The CLSCTX.</param>
    /// <param name="iid">The interface.</param>
    /// <param name="instance">Receives the object.</param>
    /// <returns>The HRESULT.</returns>
    internal static int Create(RedirectionContext context, in Guid clsid, nint outer, uint classContext, in Guid iid, out nint instance)
    {
        instance = 0;
        AudioTrace.Count($"libcef CoCreateInstance {clsid}");
        try
        {
            if (clsid == DeviceEnumerator)
            {
                return CreateEnumerator(context, clsid, classContext, iid, out instance);
            }

            int status = Com.CreateInstance(in clsid, outer, classContext, in iid, out instance);
            if (clsid == SpVoice && status == ComNative.Ok)
            {
                RedirectVoice(context, instance);
            }

            return status;
        }
        catch (Exception error) when (context.Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return ComNative.Failed;
        }
    }

    /// <summary>Reports a class-object request for a redirected class, which would create it outside the redirection.</summary>
    /// <param name="context">The mixer that records the failure.</param>
    /// <param name="clsid">The class asked for.</param>
    internal static void CheckClassObject(RedirectionContext context, Guid clsid)
    {
        AudioTrace.Count($"libcef CoGetClassObject {clsid}");
        if (clsid == DeviceEnumerator || clsid == SpVoice)
        {
            context.Refuse($"Chromium asked CoGetClassObject for {clsid}; that path is not redirected, so its audio would play outside the mix.");
        }
    }

    private static int CreateEnumerator(RedirectionContext context, in Guid clsid, uint classContext, in Guid iid, out nint instance)
    {
        instance = 0;
        Guid enumerator = typeof(IMMDeviceEnumerator).GUID;
        int status = Com.CreateInstance(in clsid, 0, classContext, in enumerator, out nint real);
        if (status != ComNative.Ok)
        {
            return status;
        }

        IMMDeviceEnumerator endpoints = Probe.Endpoints(ComNative.Take<IMMDeviceEnumerator>(real), context.Clock);
        instance = Com.Expose(new RedirectingEnumerator(endpoints, context.Clock), iid);
        AudioTrace.Count("MMDeviceEnumerator wrapped");
        AudioTrace.Note($"CoCreateInstance(MMDeviceEnumerator, {iid}) -> DENICE enumerator");
        return instance == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    private static void RedirectVoice(RedirectionContext context, nint created)
    {
        nint voice = Com.QueryInterface(created, SpVoiceInterface);
        if (voice == 0)
        {
            context.Refuse("Chromium's SAPI voice has no ISpVoice interface.");
            return;
        }

        nint stream = Com.Expose(new SapiOutputStream(context.Mixer, context.Clock), typeof(ISpStreamFormat).GUID);

        // ISpVoice::SetOutput: IUnknown (3) + ISpNotifySource (7) + ISpEventSource (3), then SetOutput at slot 13.
        int status = Com.CallMethod(voice, 13, stream, 0);
        _ = Com.Release(stream);
        _ = Com.Release(voice);
        AudioTrace.Count("SpVoice SetOutput");
        AudioTrace.Note($"CoCreateInstance(SpVoice): ISpVoice::SetOutput(DENICE 48 kHz 16-bit mono stream, FALSE) -> 0x{status:x8}");
        if (status != ComNative.Ok)
        {
            context.Refuse($"ISpVoice::SetOutput failed with 0x{status:x8}; page speech would play outside the mix.");
        }
    }

    /// <summary>The target of libcef.dll's COM activation replacements.</summary>
    /// <param name="redirection">The mixer and clock the redirected objects use.</param>
    private sealed class Activation(RedirectionContext redirection) : IComActivationTarget
    {
        public int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance) =>
            Create(redirection, clsid, outer, context, iid, out instance);

        public void OnClassObject(in Guid clsid) => CheckClassObject(redirection, clsid);
    }
}
