// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Helpers;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux;

/// <summary>
/// Registers the Linux desktop's own services: the X11 window and its startup error scope, the CUDA and GStreamer encoder
/// with its audio input and recording file, the mixer output, the mixing of redirected streams, the CEF host, the browser
/// audio redirection with its PulseAudio and ALSA sides, the exit signal of a watched process, the Reduce Motion setting,
/// page speech, and the helper processes. The Linux platform services call it.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<LinuxDesktopWindow>(_ => new LinuxDesktopWindow());
        r.Shared<IDesktopWindow>(l => l.Get<LinuxDesktopWindow>());
        r.Shared<IWindowFrames>(l => l.Get<LinuxDesktopWindow>());
        r.Shared<IVideoEncoder>(_ => new LinuxVideoEncoder());
        r.Shared<AudioInputMaker>(_ => source => new GstAudioInput(source));
        r.Shared<RecordingFileMaker>(_ => LinuxPosixVariant.CreateRecordingFile);
        r.Shared<IMixerOutput>(_ => new LinuxMixerOutput());
        r.Shared<IRedirectedSource>(_ => new LinuxRedirectedSource());
        r.Shared<IChromiumHost>(_ => new LinuxChromiumHost());
        r.Shared<IProcessExits>(_ => new LinuxProcessExits());
        r.Shared<IReduceMotionSetting>(_ => new LinuxReduceMotion());
        r.Shared<IDisplayThreadPriority>(_ => new LinuxDisplayThreadPriority());
        r.Shared<ILatencyCriticalActivity>(_ => new LinuxLatencyCriticalActivity());
        r.Shared<IBrowserAudioRedirection>(_ => new LinuxBrowserAudioRedirection());
        r.Shared<IPulseRedirection>(_ => new PulseRedirection());
        r.Shared<IAlsaRedirection>(_ => new AlsaRedirection());
        r.Shared<IPageSpeech>(l => LinuxSpeechEngines.Installed ? new PageSpeech() : l.Get<NoPageSpeech>());
        r.Shared<ISpeechBridgeObserver>(_ => new NoSpeechBridgeObserver());
        r.Shared<IPlatformHelperProcesses>(_ => new LinuxHelperProcesses());
        r.Shared<HelperProcessMaker>(_ => (path, arguments) => new LinuxHelperProcess(LinuxHelperProcess.Launch(path, arguments)));
    }
}
