// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// Selects a concrete H.264 factory on the CUDA device that owns the compositor frames. It keeps the selection — a fixed
/// (read-only) device association equal to the input context's device, the shared context, and the rejection of any
/// encoder that does not answer with the input context (a CPU fallback) — and reaches GStreamer only through
/// <see cref="IGstMedia"/>.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "The pipeline owner releases its retained element reference after stopping native processing.")]
internal sealed class GstHardwareEncoder : IDisposable
{
    private const string DeviceProperty = "cuda-device-id";
    private nint _element;

    private GstHardwareEncoder(nint element, string factoryName)
    {
        _element = element;
        FactoryName = factoryName;
    }

    /// <summary>Gets the borrowed element pointer retained by this owner.</summary>
    internal nint Element => _element != 0 ? _element : throw new ObjectDisposedException(nameof(GstHardwareEncoder));

    /// <summary>Gets the actual selected plugin factory name.</summary>
    internal string FactoryName { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_element != 0)
        {
            ServiceLookup.Get<IGstMedia>().Release(_element);
            _element = 0;
        }
    }

    /// <summary>Discovers a packaged device-specific encoder compatible with the requested CUDA frame layout.</summary>
    /// <param name="cuda">The exact context that owns every input frame.</param>
    /// <param name="width">The recording width.</param>
    /// <param name="height">The recording height.</param>
    /// <param name="framesPerSecond">The frame rate the desktop records at.</param>
    /// <returns>The retained encoder, with its shared CUDA context supplied.</returns>
    internal static GstHardwareEncoder Create(LinuxCudaContext cuda, int width, int height, int framesPerSecond)
    {
        ArgumentNullException.ThrowIfNull(cuda);
        IGstMedia media = ServiceLookup.Get<IGstMedia>();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerSecond);
        IReadOnlyList<string> factories = media.H264Factories(InputCaps(width, height, framesPerSecond));
        uint device = media.ReadUInt(cuda.Context, DeviceProperty, requireReadOnly: false)
            ?? throw new NotSupportedException("The input CUDA context did not identify its device.");
        foreach (string name in factories)
        {
            nint element = media.CreateElement(name, "libgstnvcodec.so", "hardware-video-encoder");
            bool retained = false;
            try
            {
                // Auto-selection exposes a writable device property. It can
                // silently choose another GPU when input memory is unsupported.
                if (media.ReadUInt(element, DeviceProperty, requireReadOnly: true) != device)
                {
                    continue;
                }

                media.ShareCudaContext(element, cuda.Context, ServiceLookup.Get<ICudaDriver>());
                media.RefSink(element);
                retained = true;
                return new GstHardwareEncoder(element, name);
            }
            finally
            {
                if (!retained)
                {
                    media.Release(element);
                }
            }
        }

        throw new NotSupportedException("No packaged hardware H.264 encoder accepts RGBA CUDA memory on the compositor device.");
    }

    /// <summary>Describes the exact shared source and hardware-selection input caps.</summary>
    /// <param name="width">The recording width.</param>
    /// <param name="height">The recording height.</param>
    /// <param name="framesPerSecond">The frame rate the desktop records at.</param>
    /// <returns>The caps description.</returns>
    internal static string InputCaps(int width, int height, int framesPerSecond) => string.Create(
        CultureInfo.InvariantCulture,
        $"video/x-raw(memory:CUDAMemory),format=RGBA,width={width},height={height},framerate={framesPerSecond}/1,interlace-mode=progressive");

    /// <summary>Requires the encoder's context query to return the exact input-memory context.</summary>
    /// <param name="cuda">The context used for every device frame.</param>
    /// <remarks>Call after READY and before the first frame, then after any pipeline state reconstruction.</remarks>
    internal void RequireContext(LinuxCudaContext cuda)
    {
        ArgumentNullException.ThrowIfNull(cuda);
        if (!ServiceLookup.Get<IGstMedia>().QueryCudaContext(Element, out nint context))
        {
            throw new NotSupportedException("The selected encoder did not report its active CUDA context.");
        }

        if (context == 0 || context != cuda.Context)
        {
            throw new NotSupportedException("The selected encoder does not share the input CUDA context; CPU fallback is rejected.");
        }
    }
}
