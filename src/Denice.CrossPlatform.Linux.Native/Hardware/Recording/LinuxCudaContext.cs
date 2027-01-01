// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// Copies compositor textures into device-only CUDA storage on the matching GPU, without waiting: each copy maps the
/// registered texture, copies it asynchronously and unmaps it on the context's own CUDA stream, which orders it after the
/// GL work issued before it and the GL work issued after it behind it, and records a CUDA event that says when it is done
/// (frame-ownership design, approved by Tim on 2026-12-05). The device storage is a pool of at most the capacity's
/// allocations at the recording size, each made on first use and reused once its frame is released, with no CUDA wait;
/// they are freed only at teardown or when the recording size changes. The frames are pooled too, each with the handle
/// <see cref="ICudaCapture"/> hands out, made once. It keeps the decisions — device matching, the CUDA context stack, the
/// texture registration, the event, storage and frame pools, device-frame ownership and the teardown guards — and reaches
/// CUDA only through <see cref="ICudaDriver"/>, so that logic runs against a fake on any machine. The recorder disposes it
/// once every frame is released, before graphics shutdown, and reads <see cref="CleanupFailure"/> afterwards; <see cref="ICudaCapture"/> hands it out
/// as its owner's <see cref="ICudaRecordingContext"/>.
/// </summary>
internal sealed class LinuxCudaContext : ICudaRecordingContext
{
    /// <summary>CUDA_ERROR_NOT_READY: an event's work is still running.</summary>
    internal const int NotReady = 600;

    private readonly System.Threading.Lock _gate = new();
    private readonly int _frameCapacity;
    private readonly HashSet<DeviceFrame> _frames = [];
    private readonly Stack<DeviceFrame> _freeFrames = new();
    private readonly List<Handle> _events = [];
    private readonly Stack<Handle> _freeEvents = new();
    private readonly List<ulong> _storage = [];
    private readonly Stack<ulong> _freeStorage = new();
    private nuint _storageBytes;
    private nint _context;
    private Handle? _stream;
    private uint _registeredTexture;
    private Handle? _resource;
    private bool _contextStackFailed;
    private bool _copyFailed;
    private Exception? _releaseFailure;
    private Exception? _cleanupFailure;

    private LinuxCudaContext(nint context, int frameCapacity)
    {
        _context = context;
        _frameCapacity = frameCapacity;
    }

    /// <inheritdoc />
    public int OutstandingFrames
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count;
            }
        }
    }

    /// <inheritdoc />
    public Exception? CleanupFailure
    {
        get
        {
            lock (_gate)
            {
                return _cleanupFailure;
            }
        }
    }

    /// <summary>Gets the CUDA context handle, while the context is open.</summary>
    internal nint Context => _context != 0 ? _context : throw new ObjectDisposedException(nameof(LinuxCudaContext));

    /// <summary>
    /// Gets the retained device frames, oldest first: each frame's recording slot and how many GStreamer memory references
    /// still hold it. A frame whose slots are long past but which GStreamer still holds shows that
    /// GStreamer, not the recorder, keeps the frames that stop the recording taking new ones.
    /// </summary>
    internal string HeldFrames
    {
        get
        {
            lock (_gate)
            {
                return string.Join(' ', _frames.OrderBy(frame => frame.Slot).Select(frame => string.Create(CultureInfo.InvariantCulture, $"{frame.Slot}x{frame.NativeReferences}")));
            }
        }
    }

    /// <summary>Gets a native-release failure that must fail recording finalization.</summary>
    internal Exception? ReleaseFailure
    {
        get
        {
            lock (_gate)
            {
                return _releaseFailure;
            }
        }
    }

    /// <inheritdoc />
    public string DescribeHeldFrames() => HeldFrames;

    /// <summary>
    /// Unregisters the texture, frees the storage pool, destroys the events and the stream and releases the context; later
    /// calls do nothing once that succeeded. It never throws: a teardown that cannot run (frames still held, or the context
    /// stack failed earlier) or whose CUDA step fails leaves what remains retained and is recorded as
    /// <see cref="CleanupFailure"/>, which a later call that succeeds clears.
    /// </summary>
    /// <remarks>
    /// No GL context is made current: the encoder may close on a finalization worker while the frames thread keeps the
    /// window's context, and unregistering, freeing and destroying need only the CUDA context.
    /// </remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_context == 0)
            {
                return;
            }

            try
            {
                TearDown();
                _cleanupFailure = null;
            }
            catch (InvalidOperationException failure)
            {
                // Every teardown failure is one: a refused teardown, a CUDA status, or a context the stack could not restore.
                _cleanupFailure = failure;
            }
        }
    }

    /// <summary>
    /// Selects the CUDA device associated with the compositor GL context, which the caller made current on the calling
    /// thread (the frames thread), and opens the context's copy stream.
    /// </summary>
    /// <param name="frameCapacity">The most device frames a recording keeps in flight, and so the size of the pools.</param>
    /// <returns>The device-matched CUDA context.</returns>
    internal static LinuxCudaContext Create(int frameCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCapacity);
        ICudaDriver driver = ServiceLookup.Get<ICudaDriver>();
        Require(driver.Initialize(), "initialize the CUDA driver");
        (int status, uint count, int device) = driver.GetGlDevices();
        Require(status, "identify the compositor CUDA device");
        if (count != 1 || device < 0)
        {
            throw new NotSupportedException("CUDA recording requires one device matching the compositor GL context.");
        }

        if (!driver.LoadGstCuda())
        {
            throw new NotSupportedException("The host CUDA driver does not provide GStreamer's required API.");
        }

        nint context = driver.NewContext((uint)device);
        if (context == 0)
        {
            throw new NotSupportedException("GStreamer could not create the compositor's CUDA context.");
        }

        var created = new LinuxCudaContext(context, frameCapacity);
        try
        {
            created.OpenStream();
        }
        catch (Exception startup)
        {
            created.Dispose();
            if (created.CleanupFailure is { } cleanup)
            {
                throw new AggregateException("CUDA context startup and its cleanup failed; the context remains retained.", startup, cleanup);
            }

            throw;
        }

        return created;
    }

    /// <summary>
    /// Queues a copy of a completed texture into device-only storage on the copy stream, without waiting: the GL work issued
    /// before it completes first, and GL work issued after it waits for it. <see cref="IsCopied"/> says when it is done.
    /// </summary>
    /// <param name="texture">The recorded GL texture, registered with CUDA on its first copy.</param>
    /// <param name="width">The texture's width in pixels.</param>
    /// <param name="height">The texture's height in pixels.</param>
    /// <param name="slot">The recording slot the frame is for, which <see cref="HeldFrames"/> shows.</param>
    /// <returns>The owned, tightly packed RGBA device allocation, being written until <see cref="IsCopied"/>.</returns>
    internal DeviceFrame CopyTexture(uint texture, int width, int height, long slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        nuint pitch = checked((nuint)width * 4);
        nuint bytes = checked(pitch * (nuint)height);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_context == 0, this);
            if (_contextStackFailed || _copyFailed || _releaseFailure is not null)
            {
                throw new InvalidOperationException("A prior CUDA transfer requires cleanup before another frame.");
            }

            Push();
            try
            {
                DeviceFrame frame = QueueCopy(texture, width, height, pitch, bytes);
                frame.Slot = slot;
                return frame;
            }
            finally
            {
                Pop();
            }
        }
    }

    /// <summary>Asks, without waiting, whether a frame's copy is done; a done copy's event returns to the pool.</summary>
    /// <param name="frame">The frame <see cref="CopyTexture"/> made.</param>
    /// <returns>Whether the copy is done.</returns>
    internal bool IsCopied(DeviceFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            if (frame.CopyEvent is not { } copyEvent)
            {
                return true;
            }

            Push();
            int status;
            try
            {
                status = ServiceLookup.Get<ICudaDriver>().QueryEvent(copyEvent);
            }
            finally
            {
                Pop();
            }

            if (status == NotReady)
            {
                return false;
            }

            Require(status, "complete the texture copy");
            ReturnEvent(frame, copyEvent);
            return true;
        }
    }

    private static void Require(int status, string operation)
    {
        if (status != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"CUDA could not {operation}; driver status {status}."));
        }
    }

    /// <summary>Tears the context down for <see cref="Dispose"/>, under the lock, with the context still open.</summary>
    /// <exception cref="InvalidOperationException">Frames are still held, the context stack failed earlier, or a CUDA step failed.</exception>
    private void TearDown()
    {
        if (_frames.Count != 0 || _contextStackFailed)
        {
            throw new InvalidOperationException("CUDA context teardown requires released frames and a valid context stack.");
        }

        Push();
        try
        {
            ICudaDriver driver = ServiceLookup.Get<ICudaDriver>();
            if (_resource is { } resource)
            {
                Require(driver.Unregister(resource), "unregister the composition texture");
                _resource = null;
                _registeredTexture = 0;
            }

            FreeStorage(driver);
            foreach (Handle copied in _events)
            {
                Require(driver.DestroyEvent(copied), "destroy a copy event");
            }

            _events.Clear();
            _freeEvents.Clear();
            if (_stream is { } stream)
            {
                Require(driver.DestroyStream(stream), "destroy the copy stream");
                _stream = null;
            }
        }
        finally
        {
            Pop();
        }

        ServiceLookup.Get<ICudaDriver>().Release(_context);
        _context = 0;
    }

    private void OpenStream()
    {
        lock (_gate)
        {
            Push();
            try
            {
                Require(ServiceLookup.Get<ICudaDriver>().CreateStream(out _stream), "create the copy stream");
            }
            finally
            {
                Pop();
            }
        }
    }

    /// <summary>Maps, copies, unmaps and records the copy's event on the stream, under the lock with the context pushed.</summary>
    private DeviceFrame QueueCopy(uint texture, int width, int height, nuint pitch, nuint bytes)
    {
        ICudaDriver driver = ServiceLookup.Get<ICudaDriver>();
        Handle resource = Register(texture);
        Handle stream = _stream ?? throw new InvalidOperationException("The CUDA copy stream is not open.");
        Require(driver.Map(resource, stream), "map the composition texture");
        ulong device = 0;
        try
        {
            Require(driver.MappedArray(out Handle? array, resource), "get the mapped texture array");
            device = TakeStorage(driver, bytes);
            Require(driver.CopyArrayToDeviceAsync(array!, device, pitch, (nuint)height, stream), "queue the texture copy into CUDA storage");
        }
        catch
        {
            _copyFailed |= driver.Unmap(resource, stream) != 0;
            ReleaseFailedCopy(driver, device);
            throw;
        }

        int unmapped = driver.Unmap(resource, stream);
        if (unmapped != 0)
        {
            // An unmapped state CUDA did not confirm blocks every further copy until teardown.
            _copyFailed = true;
            ReleaseFailedCopy(driver, device);
            Require(unmapped, "unmap the composition texture");
        }

        Handle? copied = null;
        try
        {
            copied = TakeEvent();
            Require(driver.RecordEvent(copied, stream), "record the texture copy's event");
        }
        catch
        {
            if (copied is not null)
            {
                _freeEvents.Push(copied);
            }

            ReleaseFailedCopy(driver, device);
            throw;
        }

        DeviceFrame frame = _freeFrames.TryPop(out DeviceFrame? pooled) ? pooled : new DeviceFrame(this);
        frame.Take(device, width, height, copied);
        _ = _frames.Add(frame);
        return frame;
    }

    /// <summary>Registers the recorded texture on its first copy; a new texture replaces the registration when no copy runs.</summary>
    private Handle Register(uint texture)
    {
        if (_resource is { } registered && _registeredTexture == texture)
        {
            return registered;
        }

        ICudaDriver driver = ServiceLookup.Get<ICudaDriver>();
        if (_resource is { } replaced)
        {
            if (_frames.Any(frame => frame.CopyEvent is not null))
            {
                throw new InvalidOperationException("The recorded texture cannot change while a copy of it is running.");
            }

            Require(driver.Unregister(replaced), "unregister the replaced composition texture");
            _resource = null;
            _registeredTexture = 0;
        }

        Require(driver.RegisterImage(out Handle? resource, texture), "register the composition texture");
        _resource = resource;
        _registeredTexture = texture;
        return resource!;
    }

    /// <summary>
    /// Returns a failed copy's storage to the pool after waiting for the stream, which may still write it. A wait that
    /// fails here blocks further copies; the copy's own failure is the one reported.
    /// </summary>
    private void ReleaseFailedCopy(ICudaDriver driver, ulong device)
    {
        if (device != 0)
        {
            _copyFailed |= driver.Synchronize() != 0;
            _freeStorage.Push(device);
        }
    }

    /// <summary>
    /// Takes free storage of the recording size, allocating it on first use up to the frame capacity. Storage of
    /// another size, left from before the recording size changed, is freed first.
    /// </summary>
    private ulong TakeStorage(ICudaDriver driver, nuint bytes)
    {
        if (bytes != _storageBytes)
        {
            FreeStorage(driver);
            _storageBytes = bytes;
        }

        if (_freeStorage.TryPop(out ulong reused))
        {
            return reused;
        }

        if (_storage.Count >= _frameCapacity)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"All {_frameCapacity} recording device frames are in use."));
        }

        Require(driver.Allocate(out ulong device, bytes), "allocate device-only recording storage");
        _storage.Add(device);
        return device;
    }

    /// <summary>
    /// Frees the pooled storage no frame holds, once the GPU is idle: at teardown, or when the recording size changed.
    /// Storage a frame still holds is freed when that frame is released.
    /// </summary>
    private void FreeStorage(ICudaDriver driver)
    {
        if (_freeStorage.Count == 0)
        {
            return;
        }

        Require(driver.Synchronize(), "complete device-frame consumers");
        while (_freeStorage.TryPop(out ulong device))
        {
            Require(driver.Free(device), "release device recording storage");
            _ = _storage.Remove(device);
        }
    }

    private Handle TakeEvent()
    {
        if (_freeEvents.TryPop(out Handle? reused))
        {
            return reused;
        }

        Require(ServiceLookup.Get<ICudaDriver>().CreateEvent(out Handle? created), "create a copy event");
        _events.Add(created!);
        return created!;
    }

    private void ReturnEvent(DeviceFrame frame, Handle copyEvent)
    {
        _freeEvents.Push(copyEvent);
        frame.CopyEvent = null;
    }

    private void Push()
    {
        if (_contextStackFailed)
        {
            throw new InvalidOperationException("CUDA context-stack failure retains native resources until process teardown.");
        }

        if (!ServiceLookup.Get<ICudaDriver>().Push(Context))
        {
            throw new InvalidOperationException("GStreamer could not activate the recording CUDA context.");
        }
    }

    private void Pop()
    {
        Handle expected = ServiceLookup.Get<ICudaDriver>().Handle(Context);
        Handle? popped = ServiceLookup.Get<ICudaDriver>().Pop();
        if (popped is null || popped != expected)
        {
            _contextStackFailed = true;
            throw new InvalidOperationException("GStreamer could not restore the preceding CUDA context.");
        }
    }

    private void Release(DeviceFrame frame)
    {
        lock (_gate)
        {
            Push();
            try
            {
                ICudaDriver driver = ServiceLookup.Get<ICudaDriver>();
                if (frame.CopyEvent is { } copyEvent)
                {
                    // Only a frame released before it was captured (a closing or failed recording) can still be written.
                    Require(driver.Synchronize(), "complete the released frame's copy");
                    ReturnEvent(frame, copyEvent);
                }

                if (frame.Bytes == _storageBytes)
                {
                    // GStreamer released it and its copy is done: the storage is reused with no CUDA wait.
                    _freeStorage.Push(frame.Pointer);
                }
                else
                {
                    Require(driver.Free(frame.Pointer), "release device recording storage");
                    _ = _storage.Remove(frame.Pointer);
                }

                frame.Pointer = 0;
                _ = _frames.Remove(frame);
                _freeFrames.Push(frame);
            }
            finally
            {
                Pop();
            }
        }
    }

    /// <summary>
    /// Owns a device-only allocation until its own reference and every native memory reference have been released. The
    /// encoder keeps its own reference while the frame is its held frame, so GStreamer may wrap the same allocation again
    /// for a held slot; the allocation returns to the pool when the last of them is released, and the frame, with its
    /// handle, to the frame pool, to be taken again by a later copy.
    /// </summary>
    internal sealed class DeviceFrame : CudaFrame, IDisposable
    {
        private readonly LinuxCudaContext _owner;
        private int _nativeReferences;
        private bool _released;

        /// <summary>Initializes a new instance of the <see cref="DeviceFrame"/> class, pooled and holding nothing yet.</summary>
        /// <param name="owner">The owning context.</param>
        internal DeviceFrame(LinuxCudaContext owner)
            : base(0, 0, 0)
        {
            _owner = owner;
        }

        /// <inheritdoc />
        internal override nint Context => _owner.Context;

        /// <summary>Gets the context that owns the frame.</summary>
        internal LinuxCudaContext Owner => _owner;

        /// <summary>
        /// Gets the handle <see cref="ICudaCapture"/> hands out for this frame: made when it is asked for, so the frame keeps
        /// no handle to itself, and equal to every other handle to this frame (a record compares the frame it holds).
        /// </summary>
        internal CudaRecordingFrame Handle => new(this);

        /// <summary>Gets the size of the frame's tightly packed RGBA storage.</summary>
        internal nuint Bytes => checked((nuint)Width * 4 * (nuint)Height);

        /// <summary>Gets or sets the CUDA event recorded after the frame's copy, <see langword="null"/> once the copy is known done.</summary>
        internal Handle? CopyEvent { get; set; }

        /// <summary>Gets or sets the recording slot the frame was pushed for, or -1 before it is pushed.</summary>
        internal long Slot { get; set; } = -1;

        /// <summary>Gets the GStreamer memory references that hold the allocation; read under the owner's lock.</summary>
        internal int NativeReferences => _nativeReferences;

        /// <summary>Gets a value indicating whether GStreamer currently holds a memory reference to the allocation.</summary>
        internal bool IsNativeOwned
        {
            get
            {
                lock (_owner._gate)
                {
                    return _nativeReferences > 0;
                }
            }
        }

        /// <summary>Releases the owner's reference; the allocation is freed now, or by GStreamer's last memory reference.</summary>
        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_released)
                {
                    return;
                }

                _released = true;
                if (_nativeReferences == 0 && Pointer != 0)
                {
                    _owner.Release(this);
                }
            }
        }

        /// <summary>Takes the pooled frame for a new copy, with no reference released yet.</summary>
        /// <param name="pointer">The device pointer.</param>
        /// <param name="width">The pixel width.</param>
        /// <param name="height">The pixel height.</param>
        /// <param name="copyEvent">The event recorded after the copy.</param>
        internal void Take(ulong pointer, int width, int height, Handle copyEvent)
        {
            Pointer = pointer;
            Width = width;
            Height = height;
            CopyEvent = copyEvent;
            Slot = -1;
            _released = false;
        }

        /// <inheritdoc />
        internal override void BeginNativeOwnership()
        {
            lock (_owner._gate)
            {
                ObjectDisposedException.ThrowIf(Pointer == 0 || _released, this);
                _nativeReferences++;
            }
        }

        /// <inheritdoc />
        internal override void CancelNativeOwnership()
        {
            lock (_owner._gate)
            {
                _nativeReferences--;
            }
        }

        /// <inheritdoc />
        internal override void ReleaseNativeOwnership()
        {
            lock (_owner._gate)
            {
                _nativeReferences--;
                if (_nativeReferences == 0 && _released && Pointer != 0)
                {
                    _owner.Release(this);
                }
            }
        }

        /// <inheritdoc />
        internal override void RecordReleaseFailure(Exception error)
        {
            lock (_owner._gate)
            {
                _owner._releaseFailure ??= error;
            }
        }
    }
}
