// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ICoreMedia"/> adapter: the single owner of the <c>CoreMedia</c> framework in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class CoreMedia : ICoreMedia
{
    private const string Library = "/System/Library/Frameworks/CoreMedia.framework/CoreMedia";

    // kCMBlockBufferAssureMemoryNowFlag: the block's memory is allocated when it is created.
    private const uint AssureMemoryNow = 1;

    // Private constructor (Wall 1): only this class constructs it.
    private CoreMedia()
    {
    }

    /// <summary>Gets the Core Media owner, as its interface.</summary>
    internal static ICoreMedia Shared { get; } = new CoreMedia();

    /// <inheritdoc />
    public long HostNanoseconds() => Nanoseconds(ClockGetTime(ClockGetHostTimeClock()));

    /// <inheritdoc />
    public long HostTimeToNanoseconds(ulong hostTime) => Nanoseconds(ClockMakeHostTimeFromSystemUnits(hostTime));

    /// <inheritdoc />
    public int CreatePcmFormat(int sampleRate, int channels, out RetainedObject format)
    {
        var description = new AudioStreamFormat(sampleRate, channels);
        int status = AudioFormatDescriptionCreate(0, in description, 0, 0, 0, 0, 0, out nint created);
        format = OwnCreated(status, created);
        return status;
    }

    /// <inheritdoc />
    public int CreatePcmSampleBuffer(RetainedObject format, ReadOnlySpan<float> interleaved, int channels, long samplePosition, int sampleRate, out RetainedObject sampleBuffer)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (interleaved.Length % channels != 0)
        {
            throw new ArgumentException("The samples are not a whole number of frames.", nameof(interleaved));
        }

        nuint bytes = checked((nuint)interleaved.Length * sizeof(float));
        int status = BlockBufferCreateWithMemoryBlock(0, 0, bytes, 0, 0, 0, bytes, AssureMemoryNow, out nint created);
        using RetainedObject block = OwnCreated(status, created);
        if (status == 0)
        {
            status = BlockBufferReplaceDataBytes(interleaved, block, 0, bytes);
        }

        if (status != 0)
        {
            sampleBuffer = OwnCreated(status, 0);
            return status;
        }

        var timing = new AudioSampleTiming(samplePosition, sampleRate);
        nuint frameBytes = checked((nuint)channels * sizeof(float));
        status = SampleBufferCreateReady(0, block, format, interleaved.Length / channels, 1, in timing, 1, in frameBytes, out nint buffer);
        sampleBuffer = OwnCreated(status, buffer);
        return status;
    }

    private static long Nanoseconds(PresentationTime time) => checked((long)((Int128)time.Value * 1_000_000_000 / time.Timescale));

    // A Core Media create call hands back a +1 Core Foundation reference only on success.
    private static RetainedObject OwnCreated(int status, nint created) =>
        RetainedObject.Own(status == 0 ? created : 0, RetainedObject.Release.CoreFoundation);

    [LibraryImport(Library, EntryPoint = "CMClockGetHostTimeClock")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint ClockGetHostTimeClock();

    [LibraryImport(Library, EntryPoint = "CMClockGetTime")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial PresentationTime ClockGetTime(nint clock);

    [LibraryImport(Library, EntryPoint = "CMClockMakeHostTimeFromSystemUnits")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial PresentationTime ClockMakeHostTimeFromSystemUnits(ulong hostTime);

    [LibraryImport(Library, EntryPoint = "CMAudioFormatDescriptionCreate")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int AudioFormatDescriptionCreate(nint allocator, in AudioStreamFormat format, nuint layoutSize, nint layout, nuint cookieSize, nint cookie, nint extensions, out nint description);

    [LibraryImport(Library, EntryPoint = "CMBlockBufferCreateWithMemoryBlock")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int BlockBufferCreateWithMemoryBlock(nint allocator, nint memory, nuint length, nint blockAllocator, nint customSource, nuint offset, nuint dataLength, uint flags, out nint block);

    [LibraryImport(Library, EntryPoint = "CMBlockBufferReplaceDataBytes")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int BlockBufferReplaceDataBytes(ReadOnlySpan<float> source, RetainedObject block, nuint offset, nuint length);

    [LibraryImport(Library, EntryPoint = "CMSampleBufferCreateReady")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SampleBufferCreateReady(nint allocator, RetainedObject block, RetainedObject description, nint samples, nint timingEntries, in AudioSampleTiming timing, nint sizeEntries, in nuint sampleSize, out nint sampleBuffer);
}
