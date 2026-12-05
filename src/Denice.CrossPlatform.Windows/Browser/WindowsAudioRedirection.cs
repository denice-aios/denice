// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Installs the Windows browser-audio redirection after CefRuntime.Load and before CefRuntime.Initialize by patching
/// libcef.dll's own import slots (windows-linux-audio-proof.md, Windows interception boundary; production-audio-core):
/// the delay-load CoCreateInstance (MMDeviceEnumerator → <see cref="RedirectingEnumerator"/>; SpVoice → the real voice
/// after ISpVoice::SetOutput to a <see cref="SapiOutputStream"/>), a guard on CoGetClassObject for those two classes, and
/// the WINMM wave-out imports (<see cref="WaveOutRedirection"/>). The replacements are the native owners'
/// (<see cref="IComRuntime.HookActivation"/>, <see cref="IWaveOutHooks"/>); their targets are the registered
/// <see cref="IComActivationTarget"/> (<see cref="RedirectionActivation"/>) and <see cref="IWaveOutTarget"/>, which the
/// owners keep in their native callback slots. The real functions are DENICE's own, never the slots' previous values,
/// which may be unresolved delay-load thunks. The registered redirection probe (<see cref="IWindowsRedirectionProbe"/>,
/// adding nothing in production) sees the installed slots, supplies the endpoints and observes each redirected client.
/// Every redirected object reaches the started mixer core and the clock through the lookup.
/// </summary>
internal static class WindowsAudioRedirection
{
    /// <summary>CLSID_MMDeviceEnumerator.</summary>
    internal static readonly Guid DeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>CLSID_SpVoice.</summary>
    internal static readonly Guid SpVoice = new("96749377-3391-11D2-9EE3-00C04F797396");

    private static readonly Guid SpVoiceInterface = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");

    /// <summary>Patches libcef.dll's audio import slots; <see cref="WindowsBrowserAudioRedirection"/> does it once per process.</summary>
    internal static void Install()
    {
        PeImports cef = PeImports.Find("libcef.dll");
        AudioTrace.Note($"libcef.dll at 0x{cef.Module:x}, size 0x{cef.Size:x}, {cef.Keys.Count()} import slots");
        ComActivationHooks activation = ServiceLookup.Get<IComRuntime>().HookActivation(ServiceLookup.Get<IComActivationTarget>());
        _ = cef.Patch("delay:ole32.dll!CoCreateInstance", activation.CreateInstance);
        _ = cef.Patch("delay:ole32.dll!CoGetClassObject", activation.GetClassObject);
        ServiceLookup.Get<IWindowsRedirectionProbe>().OnInstalled(cef);
        foreach (KeyValuePair<string, nint> wave in ServiceLookup.Get<IWaveOutHooks>().Hook(ServiceLookup.Get<IWaveOutTarget>()))
        {
            cef.PatchIfPresent("winmm.dll!" + wave.Key, wave.Value);
        }
    }

    /// <summary>
    /// libcef.dll's CoCreateInstance: MMDeviceEnumerator becomes a DENICE enumerator over the real one, SpVoice speaks
    /// into the mixer, and every other class is created by DENICE's own CoCreateInstance unchanged.
    /// </summary>
    /// <param name="clsid">The class.</param>
    /// <param name="outer">The aggregating object.</param>
    /// <param name="classContext">The CLSCTX.</param>
    /// <param name="iid">The interface.</param>
    /// <param name="instance">Receives the object.</param>
    /// <returns>The HRESULT.</returns>
    internal static int Create(in Guid clsid, nint outer, uint classContext, in Guid iid, out nint instance)
    {
        instance = 0;
        AudioTrace.Count($"libcef CoCreateInstance {clsid}");
        try
        {
            if (clsid == DeviceEnumerator)
            {
                return CreateEnumerator(clsid, classContext, iid, out instance);
            }

            int status = ServiceLookup.Get<IComRuntime>().CreateInstance(in clsid, outer, classContext, in iid, out instance);
            if (clsid == SpVoice && status == ComNative.Ok)
            {
                RedirectVoice(instance);
            }

            return status;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return ComNative.Failed;
        }
    }

    /// <summary>Reports a class-object request for a redirected class, which would create it outside the redirection.</summary>
    /// <param name="clsid">The class asked for.</param>
    internal static void CheckClassObject(Guid clsid)
    {
        AudioTrace.Count($"libcef CoGetClassObject {clsid}");
        if (clsid == DeviceEnumerator || clsid == SpVoice)
        {
            Refuse($"Chromium asked CoGetClassObject for {clsid}; that path is not redirected, so its audio would play outside the mix.");
        }
    }

    /// <summary>Records a failure at a redirection callback in the started mixer core's audio recorder.</summary>
    /// <param name="error">The failure.</param>
    /// <returns>Whether it was recorded; a fatal failure is not.</returns>
    internal static bool Record(Exception error) => ServiceLookup.Get<MixerCore>().Failures.Record(CallbackSites.Redirection, error);

    /// <summary>Records a checked condition the redirection does not carry, without throwing.</summary>
    /// <param name="message">What is not carried and why.</param>
    internal static void Refuse(string message) => _ = Record(new RedirectionException(message));

    private static int CreateEnumerator(in Guid clsid, uint classContext, in Guid iid, out nint instance)
    {
        instance = 0;
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        Guid enumerator = typeof(IMMDeviceEnumerator).GUID;
        int status = com.CreateInstance(in clsid, 0, classContext, in enumerator, out nint real);
        if (status != ComNative.Ok)
        {
            return status;
        }

        IMMDeviceEnumerator endpoints = ServiceLookup.Get<IWindowsRedirectionProbe>().Endpoints(ComNative.Take<IMMDeviceEnumerator>(real));
        instance = com.Expose(new RedirectingEnumerator(endpoints), iid);
        AudioTrace.Count("MMDeviceEnumerator wrapped");
        AudioTrace.Note($"CoCreateInstance(MMDeviceEnumerator, {iid}) -> DENICE enumerator");
        return instance == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    private static void RedirectVoice(nint created)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        nint voice = com.QueryInterface(created, SpVoiceInterface);
        if (voice == 0)
        {
            Refuse("Chromium's SAPI voice has no ISpVoice interface.");
            return;
        }

        nint stream = com.Expose(new SapiOutputStream(), typeof(ISpStreamFormat).GUID);

        // ISpVoice::SetOutput: IUnknown (3) + ISpNotifySource (7) + ISpEventSource (3), then SetOutput at slot 13.
        int status = com.CallMethod(voice, 13, stream, 0);
        _ = com.Release(stream);
        _ = com.Release(voice);
        AudioTrace.Count("SpVoice SetOutput");
        AudioTrace.Note($"CoCreateInstance(SpVoice): ISpVoice::SetOutput(DENICE 48 kHz 16-bit mono stream, FALSE) -> 0x{status:x8}");
        if (status != ComNative.Ok)
        {
            Refuse($"ISpVoice::SetOutput failed with 0x{status:x8}; page speech would play outside the mix.");
        }
    }
}
