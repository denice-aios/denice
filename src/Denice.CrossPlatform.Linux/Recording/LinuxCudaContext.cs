// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// Copies compositor textures into device-only CUDA storage on the matching GPU. It keeps the decisions — device matching,
/// the CUDA context stack, transfer bookkeeping and cleanup, device-frame ownership and the teardown guards — and reaches
/// CUDA only through <see cref="ICudaDriver"/>, so that logic runs against a fake on any machine.
/// </summary>
[SuppressMessage("Design", "CA2216", Justification = "The recorder drains frames and disposes the context explicitly before graphics shutdown.")]
[SuppressMessage("Usage", "CA2213", Justification = "The recorder borrows the desktop graphics owner, which outlives the recording context.")]
internal sealed class LinuxCudaContext : IDisposable
{
    private readonly LinuxGpuContext _graphics;
    private readonly ICudaDriver _driver;
    private readonly System.Threading.Lock _gate = new();
    private readonly List<Transfer> _pending = [];
    private readonly HashSet<DeviceFrame> _frames = [];
    private nint _context;
    private bool _contextStackFailed;
    private Exception? _releaseFailure;

    private LinuxCudaContext(LinuxGpuContext graphics, ICudaDriver driver, nint context)
    {
        _graphics = graphics;
        _driver = driver;
        _context = context;
    }

    /// <summary>Gets the borrowed GstCudaContext supplied to the encoder.</summary>
    internal nint Context => _context != 0 ? _context : throw new ObjectDisposedException(nameof(LinuxCudaContext));

    /// <summary>Gets the CUDA owner, which also wraps this context's frames for GStreamer and creates its shared context.</summary>
    internal ICudaDriver Driver => _driver;

    /// <summary>Gets the number of retained device allocations.</summary>
    internal int OutstandingFrames
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count;
            }
        }
    }

    /// <summary>
    /// Gets the retained device frames, oldest first: each frame's first and last recording slot and how many GStreamer
    /// memory references still hold it. A frame whose slots are long past but which GStreamer still holds shows that
    /// GStreamer, not the recorder, keeps the frames that stop the recording taking new ones.
    /// </summary>
    internal string HeldFrames
    {
        get
        {
            lock (_gate)
            {
                return string.Join(' ', _frames.OrderBy(frame => frame.FirstSlot).Select(frame => string.Create(CultureInfo.InvariantCulture, $"{frame.FirstSlot}-{frame.LastSlot}x{frame.NativeReferences}")));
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
    [SuppressMessage("Design", "S3877", Justification = "Outstanding native references must prevent context teardown.")]
    public void Dispose()
    {
        lock (_gate)
        {
            if (_context == 0)
            {
                return;
            }

            if (_frames.Count != 0 || _contextStackFailed)
            {
                throw new InvalidOperationException("CUDA context teardown requires released frames and a valid context stack.");
            }

            _graphics.MakeCurrent();
            Push();
            try
            {
                foreach (Transfer transfer in _pending)
                {
                    transfer.Dispose();
                }

                _pending.Clear();
            }
            finally
            {
                Pop();
            }

            _driver.Release(_context);
            _context = 0;
        }
    }

    /// <summary>Selects the CUDA device associated with the current compositor GL context.</summary>
    /// <param name="graphics">The current graphics owner.</param>
    /// <param name="driver">The CUDA driver.</param>
    /// <returns>The device-matched CUDA context.</returns>
    internal static LinuxCudaContext Create(LinuxGpuContext graphics, ICudaDriver driver)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(driver);
        graphics.MakeCurrent();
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
        return context != 0 ? new LinuxCudaContext(graphics, driver, context)
            : throw new NotSupportedException("GStreamer could not create the compositor's CUDA context.");
    }

    /// <summary>Copies one completed texture without mapping pixel storage into CPU memory.</summary>
    /// <param name="texture">The immutable producer image.</param>
    /// <returns>The owned, tightly packed RGBA device allocation.</returns>
    internal DeviceFrame CopyTexture(LinuxOwnedTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        int width = texture.Width;
        int height = texture.Height;
        nuint pitch = checked((nuint)width * 4);
        nuint bytes = checked(pitch * (nuint)height);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_context == 0, this);
            if (_contextStackFailed || _pending.Count != 0 || _releaseFailure is not null)
            {
                throw new InvalidOperationException("A prior CUDA transfer requires cleanup before another frame.");
            }

            Push();
            try
            {
                var transfer = new Transfer(_driver, texture);
                _pending.Add(transfer);
                try
                {
                    Require(_driver.RegisterImage(out nint resource, texture.Texture), "register the composition texture");
                    transfer.Resource = resource;
                    Require(_driver.Map(resource), "map the composition texture");
                    transfer.Mapped = true;
                    Require(_driver.MappedArray(out nint array, transfer.Resource), "get the mapped texture array");
                    Require(_driver.Allocate(out ulong device, bytes), "allocate device-only recording storage");
                    transfer.Device = device;
                    Require(_driver.CopyArrayToDevice(array, transfer.Device, pitch, (nuint)height), "copy the texture into CUDA storage");
                    transfer.ReleaseSource();
                    var frame = new DeviceFrame(this, transfer.Device, width, height);
                    transfer.Device = 0;
                    _ = _pending.Remove(transfer);
                    _ = _frames.Add(frame);
                    return frame;
                }
                catch
                {
                    // If synchronization/unmapping fails, Dispose throws before
                    // releasing the lease. The pending transaction stays owned.
                    transfer.Dispose();
                    _ = _pending.Remove(transfer);
                    throw;
                }
            }
            finally
            {
                Pop();
            }
        }
    }

    private static void Require(int status, string operation)
    {
        if (status != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"CUDA could not {operation}; driver status {status}."));
        }
    }

    private void Push()
    {
        if (_contextStackFailed)
        {
            throw new InvalidOperationException("CUDA context-stack failure retains native resources until process teardown.");
        }

        if (!_driver.Push(Context))
        {
            throw new InvalidOperationException("GStreamer could not activate the recording CUDA context.");
        }
    }

    private void Pop()
    {
        nint expected = _driver.Handle(Context);
        nint popped = _driver.Pop();
        if (popped == 0 || popped != expected)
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
                Require(_driver.Synchronize(), "complete device-frame consumers");
                Require(_driver.Free(frame.Pointer), "release device recording storage");
                frame.Pointer = 0;
                _ = _frames.Remove(frame);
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
    /// for a held slot; the allocation is freed when the last of them is released.
    /// </summary>
    [SuppressMessage("Design", "CA2216", Justification = "The recording owner releases device frames after native consumers complete.")]
    [SuppressMessage("Usage", "CA2213", Justification = "The frame borrows its owning context, which tracks the outstanding frame count.")]
    internal sealed class DeviceFrame : ICudaFrame, IDisposable
    {
        private readonly LinuxCudaContext _owner;
        private int _nativeReferences;
        private bool _released;

        /// <summary>Initializes a new instance of the <see cref="DeviceFrame"/> class.</summary>
        /// <param name="owner">The owning context.</param>
        /// <param name="pointer">The device pointer.</param>
        /// <param name="width">The pixel width.</param>
        /// <param name="height">The pixel height.</param>
        internal DeviceFrame(LinuxCudaContext owner, ulong pointer, int width, int height)
        {
            _owner = owner;
            Pointer = pointer;
            Width = width;
            Height = height;
        }

        /// <inheritdoc />
        public nint Context => _owner.Context;

        /// <inheritdoc />
        public ulong Pointer { get; internal set; }

        /// <inheritdoc />
        public int Width { get; }

        /// <inheritdoc />
        public int Height { get; }

        /// <summary>Gets or sets the first recording slot the frame was pushed for, or -1 before it is pushed.</summary>
        internal long FirstSlot { get; set; } = -1;

        /// <summary>Gets or sets the last recording slot the frame was pushed for (later slots are held copies).</summary>
        internal long LastSlot { get; set; } = -1;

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

        /// <inheritdoc />
        public void BeginNativeOwnership()
        {
            lock (_owner._gate)
            {
                ObjectDisposedException.ThrowIf(Pointer == 0 || _released, this);
                _nativeReferences++;
            }
        }

        /// <inheritdoc />
        public void CancelNativeOwnership()
        {
            lock (_owner._gate)
            {
                _nativeReferences--;
            }
        }

        /// <inheritdoc />
        public void ReleaseNativeOwnership()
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
        public void RecordReleaseFailure(Exception error)
        {
            lock (_owner._gate)
            {
                _owner._releaseFailure ??= error;
            }
        }
    }

    [SuppressMessage("Design", "CA2216", Justification = "The context retains failed transactions and explicitly drains them before teardown.")]
    private sealed class Transfer(ICudaDriver driver, LinuxOwnedTexture texture) : IDisposable
    {
        private readonly IDisposable _lease = texture.Retain();

        internal nint Resource { get; set; }

        internal ulong Device { get; set; }

        internal bool Mapped { get; set; }

        public void Dispose()
        {
            ReleaseSource();
            if (Device != 0)
            {
                Require(driver.Free(Device), "release incomplete device recording storage");
                Device = 0;
            }
        }

        internal void ReleaseSource()
        {
            if (Resource != 0)
            {
                Require(driver.Synchronize(), "complete texture transfer");
                if (Mapped)
                {
                    Require(driver.Unmap(Resource), "unmap the composition texture");
                    Mapped = false;
                }

                Require(driver.Unregister(Resource), "unregister the composition texture");
                Resource = 0;
            }

            _lease.Dispose();
        }
    }
}
