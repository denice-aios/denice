// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;

// S3251: the diagnostic hook is implemented only by the redirection proof build.
#pragma warning disable S3251

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Installs the Windows browser-audio redirection after CefRuntime.Load and before CefRuntime.Initialize by patching
/// libcef.dll's own import slots (windows-linux-audio-proof.md, Windows interception boundary; production-audio-core):
/// the delay-load CoCreateInstance (MMDeviceEnumerator → <see cref="RedirectingEnumerator"/>; SpVoice → the real voice
/// after ISpVoice::SetOutput to a <see cref="SapiOutputStream"/>), a guard on CoGetClassObject for those two classes, and
/// the WINMM wave-out imports (<see cref="WaveOutRedirection"/>). The real functions are DENICE's own lookups, never the
/// slots' previous values, which may be unresolved delay-load thunks. The redirection proof build also logs the WinRT
/// activations and MMDevAPI ordinal 17.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: replacements exchange unmanaged COM pointers.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "A managed exception must not cross into Chromium; the first one is recorded in the mixer.")]
internal static unsafe partial class WindowsAudioRedirection
{
    /// <summary>CLSID_MMDeviceEnumerator.</summary>
    internal static readonly Guid DeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    /// <summary>CLSID_SpVoice.</summary>
    internal static readonly Guid SpVoice = new("96749377-3391-11D2-9EE3-00C04F797396");

    private static readonly Guid SpVoiceInterface = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");
    private static RedirectionContext? installed;
    private static nint realCoGetClassObject;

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
        WaveOutRedirection.Use(context);
        PeImports cef = PeImports.Find("libcef.dll");
        RedirectionDiagnostics.Note($"libcef.dll at 0x{cef.Module:x}, size 0x{cef.Size:x}, {cef.Keys.Count()} import slots");
        realCoGetClassObject = NativeLibrary.GetExport(NativeLibrary.Load("ole32.dll"), "CoGetClassObject");
        _ = cef.Patch("delay:ole32.dll!CoCreateInstance", (nint)(delegate* unmanaged<Guid*, nint, uint, Guid*, nint*, int>)&CoCreateInstance);
        _ = cef.Patch("delay:ole32.dll!CoGetClassObject", (nint)(delegate* unmanaged<Guid*, uint, nint, Guid*, nint*, int>)&CoGetClassObject);
        InstallDiagnostics(cef);
        foreach (KeyValuePair<string, nint> wave in WaveOutRedirection.Replacements)
        {
            PatchIfPresent(cef, wave.Key, wave.Value);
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
    internal static int CreateInstance(RedirectionContext context, Guid* clsid, nint outer, uint classContext, Guid* iid, nint* instance)
    {
        Guid created = *clsid;
        RedirectionDiagnostics.Count("libcef CoCreateInstance " + created);
        try
        {
            if (created == DeviceEnumerator)
            {
                return CreateEnumerator(context, clsid, classContext, iid, instance);
            }

            int status = ComNative.CoCreateInstance(clsid, outer, classContext, iid, instance);
            if (created == SpVoice && status == ComNative.Ok)
            {
                RedirectVoice(context, *instance);
            }

            return status;
        }
        catch (Exception error)
        {
            context.Mixer.Fail("Browser audio redirection CoCreateInstance failed: " + error.Message);
            RedirectionDiagnostics.Note("FAILED CoCreateInstance: " + error);
            return ComNative.Failed;
        }
    }

    /// <summary>Reports a class-object request for a redirected class, which would create it outside the redirection.</summary>
    /// <param name="context">The mixer that records the failure.</param>
    /// <param name="clsid">The class asked for.</param>
    internal static void CheckClassObject(RedirectionContext context, Guid clsid)
    {
        RedirectionDiagnostics.Count("libcef CoGetClassObject " + clsid);
        if (clsid == DeviceEnumerator || clsid == SpVoice)
        {
            context.Mixer.Fail($"Chromium asked CoGetClassObject for {clsid}; that path is not redirected, so its audio would play outside the mix.");
        }
    }

    private static void PatchIfPresent(PeImports cef, string key, nint replacement)
    {
        if (cef.Slot(key) == 0)
        {
            RedirectionDiagnostics.Note("absent import " + key);
            return;
        }

        _ = cef.Patch(key, replacement);
    }

    private static int CreateEnumerator(RedirectionContext context, Guid* clsid, uint classContext, Guid* iid, nint* instance)
    {
        Guid enumerator = typeof(IMMDeviceEnumerator).GUID;
        nint real = 0;
        int status = ComNative.CoCreateInstance(clsid, 0, classContext, &enumerator, &real);
        if (status != ComNative.Ok)
        {
            return status;
        }

        var wrapper = new RedirectingEnumerator(ComNative.Wrap<IMMDeviceEnumerator>(real), context.Clock);
        _ = ComNative.Release(real);
        *instance = ComNative.Expose(wrapper, *iid);
        RedirectionDiagnostics.Count("MMDeviceEnumerator wrapped");
        RedirectionDiagnostics.Note($"CoCreateInstance(MMDeviceEnumerator, {*iid}) -> DENICE enumerator");
        return *instance == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    private static void RedirectVoice(RedirectionContext context, nint created)
    {
        nint voice = ComNative.QueryInterface(created, SpVoiceInterface);
        if (voice == 0)
        {
            context.Mixer.Fail("Chromium's SAPI voice has no ISpVoice interface.");
            return;
        }

        nint stream = ComNative.Expose(new SapiOutputStream(context.Mixer, context.Clock), typeof(ISpStreamFormat).GUID);

        // ISpVoice::SetOutput: IUnknown (3) + ISpNotifySource (7) + ISpEventSource (3), then SetOutput at slot 13.
        int status = ComNative.Call(voice, 13, stream, 0);
        _ = ComNative.Release(stream);
        _ = ComNative.Release(voice);
        RedirectionDiagnostics.Count("SpVoice SetOutput");
        RedirectionDiagnostics.Note($"CoCreateInstance(SpVoice): ISpVoice::SetOutput(DENICE 48 kHz 16-bit mono stream, FALSE) -> 0x{status:x8}");
        if (status != ComNative.Ok)
        {
            context.Mixer.Fail($"ISpVoice::SetOutput failed with 0x{status:x8}; page speech would play outside the mix.");
        }
    }

    [UnmanagedCallersOnly]
    private static int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance) =>
        installed is { } redirection ? CreateInstance(redirection, clsid, outer, context, iid, instance) : ComNative.CoCreateInstance(clsid, outer, context, iid, instance);

    [UnmanagedCallersOnly]
    private static int CoGetClassObject(Guid* clsid, uint context, nint server, Guid* iid, nint* instance)
    {
        if (installed is { } redirection)
        {
            CheckClassObject(redirection, *clsid);
        }

        return ((delegate* unmanaged<Guid*, uint, nint, Guid*, nint*, int>)realCoGetClassObject)(clsid, context, server, iid, instance);
    }

    /// <summary>Redirection proof build only: logs the WinRT activations and identifies MMDevAPI ordinal 17.</summary>
    /// <param name="cef">libcef.dll's import slots.</param>
    static partial void InstallDiagnostics(PeImports cef);
}
