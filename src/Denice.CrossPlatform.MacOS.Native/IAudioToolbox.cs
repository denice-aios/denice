// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The AudioToolbox framework: the one owner of <c>AudioToolbox</c> in the native owner table (core-layering design §2:
/// mixer output, AUHAL hooks, converter). It hands out safe surfaces only: an output unit whose render callback reaches an
/// <see cref="IAudioRenderTarget"/> with span views of the device's buffers, a Chromium render callback pulled into
/// pinned managed buffers, an AudioConverter fed by an
/// <see cref="IAudioConverterSource"/>, and the replacements of another image's AudioToolbox entries that report to an
/// <see cref="IAudioUnitHookTarget"/>. Every pointer, function-pointer call and callback address stays inside the owner.
/// </summary>
internal interface IAudioToolbox
{
    /// <summary>
    /// Opens, configures and starts a default-output unit for packed non-interleaved float stereo through DENICE's own
    /// AudioToolbox imports, which reach the real functions even while another image's entries are replaced.
    /// </summary>
    /// <param name="target">Receives each render cycle on Core Audio's real-time thread.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <returns>The started unit; disposing it stops and disposes the unit.</returns>
    AudioOutputUnit StartOutputUnit(IAudioRenderTarget target, double sampleRate);

    /// <summary>
    /// Pulls a render callback another client registered (in production a Chromium stream's): calls it with the buffers'
    /// first <paramref name="channels"/> channels pointed at, so its caller holds no pointers and runs against a fake
    /// toolbox.
    /// </summary>
    /// <param name="callback">The render callback, with a non-zero procedure.</param>
    /// <param name="time">The time the callback is given; a time with no AudioTimeStamp gets one of its own.</param>
    /// <param name="buffers">The channel buffers to fill.</param>
    /// <param name="channels">The channels to fill.</param>
    /// <param name="frames">The frames to fill, at most the buffers' capacity.</param>
    /// <returns>The callback's OSStatus; anything but zero means the buffers hold no usable samples.</returns>
    int Render(AudioRenderCallback callback, AudioRenderTime time, RenderBufferList buffers, int channels, int frames);

    /// <summary>Creates a high-quality AudioConverter between two non-interleaved float stereo rates.</summary>
    /// <param name="sourceRate">The input rate.</param>
    /// <param name="destinationRate">The output rate.</param>
    /// <param name="source">The converter's input, pulled on the thread that calls <see cref="Convert"/>.</param>
    /// <param name="converter">Receives the converter when it is created.</param>
    /// <returns>The OSStatus of <c>AudioConverterNew</c>; zero on success.</returns>
    int CreateConverter(double sourceRate, double destinationRate, IAudioConverterSource source, out AudioConverterHandle? converter);

    /// <summary>Converts into the first two channels of <paramref name="output"/>, pulling the converter's source.</summary>
    /// <param name="converter">The converter.</param>
    /// <param name="output">The stereo output buffers.</param>
    /// <param name="frames">The frames to produce.</param>
    /// <param name="produced">Receives the frames produced.</param>
    /// <returns>The OSStatus of <c>AudioConverterFillComplexBuffer</c>.</returns>
    int Convert(AudioConverterHandle converter, RenderBufferList output, int frames, out int produced);

    /// <summary>Forgets the converter's history (<c>AudioConverterReset</c>).</summary>
    /// <param name="converter">The converter.</param>
    void ResetConverter(AudioConverterHandle converter);

    /// <summary>
    /// Builds the replacements for another image's <c>AudioComponentInstanceNew</c>, <c>AudioUnitSetProperty</c>,
    /// <c>AudioOutputUnitStart</c>, <c>AudioOutputUnitStop</c> and <c>AudioComponentInstanceDispose</c> entries, keyed by
    /// the image's symbol names, once per process. Each replacement reports to <paramref name="target"/> and calls the real
    /// function for whatever the target does not take over.
    /// </summary>
    /// <param name="target">The hook target.</param>
    /// <returns>Each symbol's replacement address, for <see cref="IImagePatcher.RebindImage"/>.</returns>
    IReadOnlyDictionary<string, nint> RedirectionHooks(IAudioUnitHookTarget target);
}
