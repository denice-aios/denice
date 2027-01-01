// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The target of libcef.dll's COM activation replacements (<see cref="IComRuntime.HookActivation"/>): MMDeviceEnumerator
/// becomes a DENICE enumerator over the endpoint source, SpVoice speaks into the sink, and every other class is created by
/// DENICE's own <c>CoCreateInstance</c> unchanged. A failure is recorded through the sink, never unwound into Chromium.
/// </summary>
/// <param name="sink">The redirection's sink.</param>
internal sealed class CefActivation(ICefAudioSink sink) : IComActivationTarget
{
    private static readonly Guid SpVoiceInterface = new("6C44DF74-72B9-4992-A1EC-EF996E0422D4");

    /// <inheritdoc />
    public int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance)
    {
        instance = 0;
        if (sink.IsTracing)
        {
            sink.Count(string.Create(CultureInfo.InvariantCulture, $"libcef CoCreateInstance {clsid}"), 1);
        }

        try
        {
            if (clsid == ComNative.DeviceEnumerator)
            {
                return CreateEnumerator(clsid, context, iid, out instance);
            }

            int status = ServiceLookup.Get<IComRuntime>().CreateInstance(in clsid, outer, context, in iid, out instance);
            if (clsid == ComNative.SpVoice && status == ComNative.Ok)
            {
                RedirectVoice(instance);
            }

            return status;
        }
        catch (Exception error) when (sink.Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return ComNative.Failed;
        }
    }

    /// <inheritdoc />
    /// <remarks>A class-object request for a redirected class would create it outside the redirection, so it is refused.</remarks>
    public void OnClassObject(in Guid clsid)
    {
        if (sink.IsTracing)
        {
            sink.Count(string.Create(CultureInfo.InvariantCulture, $"libcef CoGetClassObject {clsid}"), 1);
        }

        if (clsid == ComNative.DeviceEnumerator || clsid == ComNative.SpVoice)
        {
            sink.Refuse(string.Create(CultureInfo.InvariantCulture, $"Chromium asked CoGetClassObject for {clsid}; that path is not redirected, so its audio would play outside the mix."));
        }
    }

    private int CreateEnumerator(in Guid clsid, uint classContext, in Guid iid, out nint instance)
    {
        instance = 0;
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        Guid enumerator = typeof(IMMDeviceEnumerator).GUID;
        int status = com.CreateInstance(in clsid, 0, classContext, in enumerator, out nint real);
        if (status != ComNative.Ok)
        {
            return status;
        }

        IMMDeviceEnumerator endpoints = ServiceLookup.Get<ICefImportsProbe>().Endpoints(ServiceLookup.Get<IComShapes>().Take<IMMDeviceEnumerator>(real), sink);
        instance = com.Expose(new RedirectingEnumerator(endpoints, sink), iid);
        sink.Count("MMDeviceEnumerator wrapped", 1);
        if (sink.IsTracing)
        {
            sink.Note(string.Create(CultureInfo.InvariantCulture, $"CoCreateInstance(MMDeviceEnumerator, {iid}) -> DENICE enumerator"));
        }

        return instance == 0 ? ComNative.NoInterface : ComNative.Ok;
    }

    private void RedirectVoice(nint created)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        nint voice = com.QueryInterface(created, SpVoiceInterface);
        if (voice == 0)
        {
            sink.Refuse("Chromium's SAPI voice has no ISpVoice interface.");
            return;
        }

        nint stream = com.Expose(new SapiOutputStream(sink), typeof(ISpStreamFormat).GUID);

        // ISpVoice::SetOutput: IUnknown (3) + ISpNotifySource (7) + ISpEventSource (3), then SetOutput at slot 13.
        int status = com.CallMethod(voice, 13, stream, 0);
        _ = com.Release(stream);
        _ = com.Release(voice);
        sink.Count("SpVoice SetOutput", 1);
        if (sink.IsTracing)
        {
            sink.Note(string.Create(CultureInfo.InvariantCulture, $"CoCreateInstance(SpVoice): ISpVoice::SetOutput(DENICE 48 kHz 16-bit mono stream, FALSE) -> 0x{status:x8}"));
        }

        if (status != ComNative.Ok)
        {
            sink.Refuse(string.Create(CultureInfo.InvariantCulture, $"ISpVoice::SetOutput failed with 0x{status:x8}; page speech would play outside the mix."));
        }
    }
}
