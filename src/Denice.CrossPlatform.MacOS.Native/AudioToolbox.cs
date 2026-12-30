// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IAudioToolbox"/> adapter: the single owner of the <c>AudioToolbox</c> framework in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members, and DENICE's own imports are not another
/// image's replaced entries, so they reach the real functions. Its <c>[UnmanagedCallersOnly]</c> trampolines (the output
/// unit's render callback, the converter's input procedure and the hook replacements) only read their native arguments
/// into managed values and handles and call a target interface. Another image's imports are rewritten through
/// <see cref="IImagePatcher"/>, inside this assembly. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed unsafe partial class AudioToolbox : IAudioToolbox
{
    /// <summary>The byte alignment of a channel buffer handed to a render callback: Chromium's AudioBus requires 16
    /// (AudioBus::kChannelAlignment) and stops the process otherwise.</summary>
    internal const int ChannelAlignment = 16;

    /// <summary>kAudioUnitProperty_SetRenderCallback.</summary>
    private const uint SetRenderCallbackProperty = 23;

    /// <summary>kAudioUnitProperty_StreamFormat.</summary>
    private const uint StreamFormatProperty = 8;

    private const string Library = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const uint CurrentDeviceProperty = 2000;
    private const uint ChannelLayoutProperty = 19;
    private const uint InputScope = 1;
    private const uint UseChannelDescriptions = 0;
    private const uint QualityProperty = 0x73726371; // 'srcq'
    private const uint QualityHigh = 0x60;
    private const uint PrimeMethodProperty = 0x70726D6D; // 'prmm'
    private const uint PrimeMethodNormal = 1;
    private const uint PrimeInfoProperty = 0x7072696D; // 'prim'
    private const uint SampleTimeValid = 1;
    private const uint HostTimeValid = 2;
    private const int TimestampLongs = 8;
    private const int ParameterError = -50;
    private const string CoreAudioLibrary = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const uint NominalSampleRateProperty = 0x6E737274; // 'nsrt'
    private const uint StreamsProperty = 0x73746D23; // 'stm#'
    private const uint GlobalScope = 0x676C6F62; // 'glob'
    private const uint DeviceOutputScope = 0x6F757470; // 'outp'
    private const uint DeviceInputScope = 0x696E7074; // 'inpt'
    private const uint MainElement = 0;
    private static IAudioUnitHookTarget? hooks;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioToolbox"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal AudioToolbox()
    {
    }

    /// <inheritdoc />
    public IDisposable StartOutputUnit(IAudioRenderTarget target, double sampleRate)
    {
        ArgumentNullException.ThrowIfNull(target);
        var description = new ComponentDescription(0x61756F75, 0x64656620, 0x6170706C, 0, 0);
        nint component = AudioComponentFindNext(0, ref description);
        if (component == 0)
        {
            throw new InvalidOperationException("No default output audio unit was found.");
        }

        nint unit;
        Check(AudioComponentInstanceNew(component, &unit), "AudioComponentInstanceNew");
        GCHandle context = GCHandle.Alloc(new OutputCycle(target));
        try
        {
            AudioStreamFormat format = AudioStreamFormat.FloatNonInterleaved(sampleRate, 2);
            Check(AudioUnitSetProperty(unit, StreamFormatProperty, InputScope, 0, &format, (uint)sizeof(AudioStreamFormat)), "set mixer format");
            var callback = new AudioRenderCallback((nint)(delegate* unmanaged<nint, uint*, nint, uint, uint, nint, int>)&RenderOutput, GCHandle.ToIntPtr(context));
            Check(AudioUnitSetProperty(unit, SetRenderCallbackProperty, InputScope, 0, &callback, (uint)sizeof(AudioRenderCallback)), "set mixer callback");
            Check(AudioUnitInitialize(unit), "AudioUnitInitialize");
            Check(AudioOutputUnitStart(unit), "AudioOutputUnitStart");
        }
        catch
        {
            ReleaseOutputUnit(unit);
            context.Free();
            throw;
        }

        return AudioOutputUnit.Own(unit, context);
    }

    /// <inheritdoc />
    public IReadOnlyList<ReboundImport> RedirectOutputUnits(string imageSuffix, IAudioUnitHookTarget target)
    {
        ArgumentException.ThrowIfNullOrEmpty(imageSuffix);
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref hooks, target, null) is not null)
        {
            throw new InvalidOperationException("The AudioToolbox redirection hooks are already installed in this process.");
        }

        var replacements = new Dictionary<string, nint>(StringComparer.Ordinal)
        {
            ["_AudioComponentInstanceNew"] = (nint)(delegate* unmanaged<nint, nint*, int>)&ReplaceInstanceNew,
            ["_AudioUnitSetProperty"] = (nint)(delegate* unmanaged<nint, uint, uint, uint, void*, uint, int>)&ReplaceSetProperty,
            ["_AudioOutputUnitStart"] = (nint)(delegate* unmanaged<nint, int>)&ReplaceStart,
            ["_AudioOutputUnitStop"] = (nint)(delegate* unmanaged<nint, int>)&ReplaceStop,
            ["_AudioComponentInstanceDispose"] = (nint)(delegate* unmanaged<nint, int>)&ReplaceDispose,
            ["_AudioObjectGetPropertyData"] = (nint)(delegate* unmanaged<uint, PropertyAddress*, uint, void*, uint*, void*, int>)&ReplaceGetPropertyData,
        };
        string image = imageSuffix.TrimStart('/');
        IReadOnlyList<ReboundSlot> slots = ServiceLookup.Get<IImagePatcher>().RebindImage(imageSuffix, replacements)
            ?? throw new InvalidOperationException($"The {image} image is not loaded.");
        if (slots.Count != replacements.Count)
        {
            throw new InvalidOperationException($"The {image} image had {slots.Count} of {replacements.Count} redirected GOT entries.");
        }

        return [.. slots.Select(slot => new ReboundImport(slot.Name, string.Create(CultureInfo.InvariantCulture, $"at 0x{slot.Slot:x} (was 0x{slot.Original:x})")))];
    }

    /// <inheritdoc />
    [AllocationFree]
    public int Render(Handle callback, AudioCycleTime time, RenderBufferList buffers, int channels, int frames) =>
        Pull(OwnHandles.Value<ClientRenderCallback, AudioRenderCallback>(callback), time, buffers, channels, frames);

    /// <inheritdoc />
    public int CreateConverter(double sourceRate, double destinationRate, IAudioConverterSource source, out OpenedConverter? converter)
    {
        ArgumentNullException.ThrowIfNull(source);
        AudioStreamFormat input = AudioStreamFormat.FloatNonInterleaved(sourceRate, 2);
        AudioStreamFormat output = AudioStreamFormat.FloatNonInterleaved(destinationRate, 2);
        nint created;
        int status = AudioConverterNew(&input, &output, &created);
        if (status != 0)
        {
            converter = null;
            return status;
        }

        uint quality = QualityHigh;
        uint prime = PrimeMethodNormal;
        _ = AudioConverterSetProperty(created, QualityProperty, sizeof(uint), &quality);
        _ = AudioConverterSetProperty(created, PrimeMethodProperty, sizeof(uint), &prime);
        uint size = 2 * sizeof(uint);
        uint* info = stackalloc uint[2];
        bool primed = AudioConverterGetProperty(created, PrimeInfoProperty, &size, info) == 0;
        AudioConverterHandle? owned = AudioConverterHandle.Own(created, GCHandle.Alloc(source));
        try
        {
            converter = new OpenedConverter(new ConverterReference(owned), primed ? (int)info[0] : 0, primed ? (int)info[1] : 0);
            owned = null;
        }
        finally
        {
            owned?.Dispose();
        }

        return 0;
    }

    /// <inheritdoc />
    [AllocationFree]
    public int Convert(Handle converter, RenderBufferList output, int frames, out int produced)
    {
        AudioConverterHandle owned = Converter(converter);
        nint list = PointAt(output, 2, frames);
        uint packets = (uint)frames;
        int status = AudioConverterFillComplexBuffer(
            owned, (nint)(delegate* unmanaged<nint, uint*, nint, nint*, nint, int>)&ProvideInput, owned.Context, &packets, list, 0);
        produced = (int)packets;
        return status;
    }

    /// <inheritdoc />
    public void ResetConverter(Handle converter) => _ = AudioConverterReset(Converter(converter));

    /// <inheritdoc />
    public void DisposeConverter(Handle converter) => Converter(converter).Dispose();

    /// <summary>Stops, uninitializes and disposes an output unit, for <see cref="AudioOutputUnit"/>.</summary>
    /// <param name="unit">The unit.</param>
    internal static void ReleaseOutputUnit(nint unit)
    {
        _ = AudioOutputUnitStop(unit);
        _ = AudioUnitUninitialize(unit);
        _ = AudioComponentInstanceDispose(unit);
    }

    /// <summary>Disposes a converter, for <see cref="AudioConverterHandle"/>.</summary>
    /// <param name="converter">The converter.</param>
    internal static void ReleaseConverter(nint converter)
    {
        if (converter != 0)
        {
            _ = AudioConverterDisposeNative(converter);
        }
    }

    /// <summary>
    /// Gets the index of the first element of <paramref name="pinned"/> that starts on a <see cref="ChannelAlignment"/>
    /// boundary, for <see cref="RenderBufferList"/>.
    /// </summary>
    /// <param name="pinned">A pinned float array at least <see cref="ChannelAlignment"/> bytes long.</param>
    /// <returns>The aligned start index.</returns>
    internal static int AlignedStart(float[] pinned)
    {
        long misalignment = Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0) % ChannelAlignment;
        return (int)((ChannelAlignment - misalignment) % ChannelAlignment) / sizeof(float);
    }

    private static AudioConverterHandle Converter(Handle converter) => OwnHandles.Value<ConverterReference, AudioConverterHandle>(converter);

    private static void Check(int status, string operation)
    {
        if (status != 0)
        {
            throw new InvalidOperationException($"The audio output could not {operation}: OSStatus {status}.");
        }
    }

    // Points the buffers' pinned AudioBufferList at the first channels, for one render of the given frames.
    private static nint PointAt(RenderBufferList buffers, int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, buffers.Channels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, buffers.Capacity);
        nint list = Marshal.UnsafeAddrOfPinnedArrayElement(buffers.Header, 0);
        *(int*)list = channels;
        for (int channel = 0; channel < channels; channel++)
        {
            SetBuffer(list, channel, buffers, channel, frames);
        }

        return list;
    }

    // One AudioBuffer of a non-interleaved list: one channel, its byte size, and its data, an aligned pinned window.
    private static void SetBuffer(nint list, int index, RenderBufferList buffers, int channel, int frames)
    {
        nint buffer = list + 8 + (16 * index);
        *(int*)buffer = 1;
        *(int*)(buffer + 4) = frames * sizeof(float);
        *(nint*)(buffer + 8) = Marshal.UnsafeAddrOfPinnedArrayElement(buffers.Storage(channel), buffers.Start(channel));
    }

    private static int Pull(AudioRenderCallback callback, AudioCycleTime time, RenderBufferList buffers, int channels, int frames)
    {
        // A pull of the output cycle in progress passes the cycle's own AudioTimeStamp on unchanged. A source
        // pulled on its own clock gets its own: the cycle's host time, and its sample time only when it has one.
        long* stamp = stackalloc long[TimestampLongs];
        nint timestamp = time.Cycle?.Stamp ?? 0;
        if (timestamp == 0)
        {
            new Span<long>(stamp, TimestampLongs).Clear();
            *(double*)stamp = time.SampleTime.GetValueOrDefault();
            *(ulong*)(stamp + 1) = time.HostTime;
            *(uint*)(stamp + 7) = time.SampleTime is null ? HostTimeValid : SampleTimeValid | HostTimeValid;
            timestamp = (nint)stamp;
        }

        nint list = PointAt(buffers, channels, frames);
        uint flags = 0;
        return ((delegate* unmanaged<nint, uint*, nint, uint, uint, nint, int>)callback.Procedure)(callback.Context, &flags, timestamp, 0, (uint)frames, list);
    }

    private static uint[] ReadChannelLabels(void* data, uint size)
    {
        // AudioChannelLayout: tag, bitmap, description count, then 20-byte descriptions starting with the label.
        uint tag = *(uint*)data;
        uint count = *((uint*)data + 2);
        if (tag != UseChannelDescriptions || size < 12 + (count * 20))
        {
            return [];
        }

        var labels = new uint[count];
        for (int index = 0; index < count; index++)
        {
            labels[index] = *(uint*)((byte*)data + 12 + (index * 20));
        }

        return labels;
    }

    [UnmanagedCallersOnly]
    private static int RenderOutput(nint context, uint* flags, nint timestamp, uint bus, uint frames, nint bufferList)
    {
        // The output unit's render callback: two non-interleaved float buffers, viewed only for this cycle.
        if (GCHandle.FromIntPtr(context).Target is OutputCycle cycle)
        {
            var left = new Span<float>(*(float**)(bufferList + 8 + 8), (int)frames);
            var right = new Span<float>(*(float**)(bufferList + 8 + 16 + 8), (int)frames);
            cycle.Begin(timestamp);
            try
            {
                cycle.Target.Render(new AudioCycleTime(*(double*)timestamp, *(ulong*)(timestamp + 8)) { Cycle = cycle }, left, right);
            }
            finally
            {
                cycle.End();
            }
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static int ProvideInput(nint converter, uint* packets, nint data, nint* descriptions, nint context)
    {
        // The converter's input procedure, on the thread converting: the source's next stereo frames.
        if (GCHandle.FromIntPtr(context).Target is not IAudioConverterSource source)
        {
            *packets = 0;
            return ParameterError;
        }

        int frames = source.Provide((int)Math.Min(*packets, int.MaxValue), out RenderBufferList input);
        *(int*)data = 2;
        SetBuffer(data, 0, input, 0, frames);
        SetBuffer(data, 1, input, 1, frames);
        *packets = (uint)frames;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int ReplaceInstanceNew(nint component, nint* instance)
    {
        int status = AudioComponentInstanceNew(component, instance);
        if (status == 0 && hooks is { } target && AudioComponentGetDescription(component, out ComponentDescription description) == 0)
        {
            target.OnCreated(new AudioUnitReference(*instance), description.SubType);
        }

        return status;
    }

    [UnmanagedCallersOnly]
    private static int ReplaceSetProperty(nint unit, uint property, uint scope, uint element, void* data, uint size)
    {
        if (data != null && hooks is { } target && new AudioUnitReference(unit) is var reference && target.Tracks(reference))
        {
            if (property == SetRenderCallbackProperty)
            {
                AudioRenderCallback callback = *(AudioRenderCallback*)data;
                if (target.OnRenderCallback(reference, callback.Procedure == 0 ? null : new ClientRenderCallback(callback)))
                {
                    return 0;
                }
            }
            else if (property == ChannelLayoutProperty && scope == InputScope && size >= 12)
            {
                target.OnChannelLabels(reference, ReadChannelLabels(data, size));
            }
            else if (property == StreamFormatProperty && scope == InputScope)
            {
                AudioStreamFormat format = *(AudioStreamFormat*)data;
                target.OnStreamFormat(reference, new OutputUnitFormat(format.SampleRate, format.Flags, format.Channels, format.Bits));
            }
            else if (property == CurrentDeviceProperty)
            {
                target.OnDevice(reference, *(uint*)data);
            }
        }

        return AudioUnitSetProperty(unit, property, scope, element, data, size);
    }

    // The image's read of a device's nominal sample rate: the real read, then the rate the target gives. Chromium sizes its
    // output streams by this read, so the target can have the browser render at the mixer's rate without touching the device.
    [UnmanagedCallersOnly]
    private static int ReplaceGetPropertyData(uint device, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size, void* data)
    {
        int status = AudioObjectGetPropertyData(device, address, qualifierSize, qualifier, size, data);
        if (status == 0 && hooks is { } target && address != null && size != null && data != null && *size == sizeof(double)
            && address->Selector == NominalSampleRateProperty && address->Scope == GlobalScope && address->Element == MainElement)
        {
            *(double*)data = target.OnNominalSampleRate(device, *(double*)data, StreamBytes(device, DeviceOutputScope) > 0 && StreamBytes(device, DeviceInputScope) == 0);
        }

        return status;
    }

    // The size of a device's stream list in one scope, or -1 when the query fails: zero only when it succeeded with no streams.
    private static long StreamBytes(uint device, uint scope)
    {
        var address = new PropertyAddress(StreamsProperty, scope, MainElement);
        uint size = 0;
        return AudioObjectGetPropertyDataSize(device, &address, 0, null, &size) == 0 ? size : -1;
    }

    [UnmanagedCallersOnly]
    private static int ReplaceStart(nint unit) =>
        hooks is { } target && target.TryStart(new AudioUnitReference(unit), out int status) ? status : AudioOutputUnitStart(unit);

    [UnmanagedCallersOnly]
    private static int ReplaceStop(nint unit) =>
        hooks is { } target && target.TryStop(new AudioUnitReference(unit), out int status) ? status : AudioOutputUnitStop(unit);

    [UnmanagedCallersOnly]
    private static int ReplaceDispose(nint unit)
    {
        hooks?.OnDisposing(new AudioUnitReference(unit));
        return AudioComponentInstanceDispose(unit);
    }

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint AudioComponentFindNext(nint component, ref ComponentDescription description);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioComponentGetDescription(nint component, out ComponentDescription description);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioComponentInstanceNew(nint component, nint* instance);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioComponentInstanceDispose(nint instance);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioUnitSetProperty(nint unit, uint property, uint scope, uint element, void* data, uint size);

    [LibraryImport(CoreAudioLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioObjectGetPropertyData(uint device, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size, void* data);

    [LibraryImport(CoreAudioLibrary)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioObjectGetPropertyDataSize(uint device, PropertyAddress* address, uint qualifierSize, void* qualifier, uint* size);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioUnitInitialize(nint unit);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioUnitUninitialize(nint unit);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioOutputUnitStart(nint unit);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioOutputUnitStop(nint unit);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterNew(AudioStreamFormat* source, AudioStreamFormat* destination, nint* converter);

    [LibraryImport(Library, EntryPoint = "AudioConverterDispose")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterDisposeNative(nint converter);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterReset(AudioConverterHandle converter);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterSetProperty(nint converter, uint property, uint size, void* data);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterGetProperty(nint converter, uint property, uint* size, void* data);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioConverterFillComplexBuffer(AudioConverterHandle converter, nint inputProcedure, nint context, uint* packets, nint output, nint descriptions);

    /// <summary>AudioComponentDescription.</summary>
    /// <param name="Type">The component type.</param>
    /// <param name="SubType">The component subtype.</param>
    /// <param name="Manufacturer">The manufacturer.</param>
    /// <param name="Flags">The flags.</param>
    /// <param name="FlagsMask">The flags mask.</param>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ComponentDescription(uint Type, uint SubType, uint Manufacturer, uint Flags, uint FlagsMask);

    /// <summary>AudioObjectPropertyAddress.</summary>
    /// <param name="Selector">The property.</param>
    /// <param name="Scope">The scope.</param>
    /// <param name="Element">The element.</param>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyAddress(uint Selector, uint Scope, uint Element);
}
