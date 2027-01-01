// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The AudioToolbox framework: the one owner of <c>AudioToolbox</c> in the native owner table (core-layering design §2:
/// mixer output, AUHAL hooks, converter). It plays the mixer through an output unit whose render callback reaches an
/// <see cref="IAudioRenderTarget"/> with span views of the device's buffers, takes another image's output units over and
/// reports them to an <see cref="IAudioUnitHookTarget"/>, pulls their clients' render callbacks into pinned managed
/// buffers, and resamples with an AudioConverter fed by an <see cref="IAudioConverterSource"/>. Every pointer,
/// function-pointer call and callback address stays inside it; units, callbacks and converters cross as opaque
/// <see cref="Handle"/>s.
/// </summary>
public interface IAudioToolbox
{
    /// <summary>
    /// Opens, configures and starts a default-output unit for packed non-interleaved float stereo through DENICE's own
    /// AudioToolbox imports, which reach the real functions even while another image's entries are replaced.
    /// </summary>
    /// <param name="target">Receives each render cycle on Core Audio's real-time thread.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <returns>The started unit; disposing it stops and disposes the unit, after which no cycle runs.</returns>
    IDisposable StartOutputUnit(IAudioRenderTarget target, double sampleRate);

    /// <summary>
    /// Replaces the <c>AudioComponentInstanceNew</c>, <c>AudioUnitSetProperty</c>, <c>AudioOutputUnitStart</c>,
    /// <c>AudioOutputUnitStop</c> and <c>AudioComponentInstanceDispose</c> imports, and Core Audio's
    /// <c>AudioObjectGetPropertyData</c> import, of the first loaded image whose path ends with
    /// <paramref name="imageSuffix"/>, once per process. Each replacement reports to <paramref name="target"/> and
    /// calls the real function for whatever the target does not take over. The replacements stay until the process exits.
    /// </summary>
    /// <param name="imageSuffix">The end of the image's path.</param>
    /// <param name="target">The hook target.</param>
    /// <returns>The imports replaced, every one of them.</returns>
    /// <exception cref="InvalidOperationException">No such image is loaded, or it lacks one of the imports.</exception>
    IReadOnlyList<ReboundImport> RedirectOutputUnits(string imageSuffix, IAudioUnitHookTarget target);

    /// <summary>
    /// Render thread: pulls a client's render callback (from <see cref="IAudioUnitHookTarget.OnRenderCallback"/>) into the
    /// buffers' first <paramref name="channels"/> channels. [AllocationFree]: DN0118 checks it and every implementation.
    /// </summary>
    /// <param name="callback">The render callback.</param>
    /// <param name="time">The time the callback is given.</param>
    /// <param name="buffers">The channel buffers to fill.</param>
    /// <param name="channels">The channels to fill.</param>
    /// <param name="frames">The frames to fill, at most the buffers' capacity.</param>
    /// <returns>The callback's OSStatus; anything but zero means the buffers hold no usable samples.</returns>
    [AllocationFree]
    int Render(Handle callback, AudioCycleTime time, RenderBufferList buffers, int channels, int frames);

    /// <summary>Creates a high-quality AudioConverter between two non-interleaved float stereo rates.</summary>
    /// <param name="sourceRate">The input rate.</param>
    /// <param name="destinationRate">The output rate.</param>
    /// <param name="source">The converter's input, pulled on the thread that calls <see cref="Convert"/>.</param>
    /// <param name="converter">Receives the converter when it is created.</param>
    /// <returns>The OSStatus of <c>AudioConverterNew</c>; zero on success.</returns>
    int CreateConverter(double sourceRate, double destinationRate, IAudioConverterSource source, out OpenedConverter? converter);

    /// <summary>
    /// Render thread: converts into the first two channels of <paramref name="output"/>. [AllocationFree]: DN0118 checks it
    /// and every implementation, and the converter's input procedure it runs.
    /// </summary>
    /// <param name="converter">The converter.</param>
    /// <param name="output">The stereo output buffers.</param>
    /// <param name="frames">The frames to produce.</param>
    /// <param name="produced">Receives the frames produced.</param>
    /// <returns>The OSStatus of <c>AudioConverterFillComplexBuffer</c>.</returns>
    [AllocationFree]
    int Convert(Handle converter, RenderBufferList output, int frames, out int produced);

    /// <summary>Forgets the converter's history (<c>AudioConverterReset</c>).</summary>
    /// <param name="converter">The converter.</param>
    void ResetConverter(Handle converter);

    /// <summary>Disposes the converter and releases its source; only the first call does anything.</summary>
    /// <param name="converter">The converter.</param>
    void DisposeConverter(Handle converter);
}
