// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="ICefAudioImports"/> task: it finds libcef.dll's import slots (<see cref="PeImports"/>, over
/// <see cref="IImagePatcher"/>) and patches the COM activation replacements of <see cref="IComRuntime"/>, whose target is
/// a <see cref="CefActivation"/> over the sink, and the wave-out replacements of <see cref="IWaveOutHooks"/>. The
/// registered <see cref="ICefImportsProbe"/> (nothing in production) sees the patched slots. It makes no native call of its
/// own. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class CefAudioImports : ICefAudioImports
{
    /// <summary>Initializes a new instance of the <see cref="CefAudioImports"/> class.</summary>
    internal CefAudioImports()
    {
    }

    /// <inheritdoc />
    public void Redirect(ICefAudioSink sink, IWaveOutTarget waveOut)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(waveOut);
        PeImports cef = PeImports.Find("libcef.dll", sink);
        if (sink.IsTracing)
        {
            sink.Note(string.Create(CultureInfo.InvariantCulture, $"libcef.dll at 0x{cef.Module:x}, size 0x{cef.Size:x}, {cef.Keys.Count()} import slots"));
        }

        ComActivationHooks activation = ServiceLookup.Get<IComRuntime>().HookActivation(new CefActivation(sink));
        _ = cef.Patch("delay:ole32.dll!CoCreateInstance", activation.CreateInstance);
        _ = cef.Patch("delay:ole32.dll!CoGetClassObject", activation.GetClassObject);
        ServiceLookup.Get<ICefImportsProbe>().OnInstalled(cef);
        foreach (KeyValuePair<string, nint> wave in ServiceLookup.Get<IWaveOutHooks>().Hook(waveOut))
        {
            cef.PatchIfPresent("winmm.dll!" + wave.Key, wave.Value);
        }
    }
}
