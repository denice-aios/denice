// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// One browser engine stream as the PulseAudio redirection keeps it from <c>pa_stream_new</c> to <c>pa_stream_unref</c>: its
/// handle, its context, the callbacks the engine set, and, once the target took it, the mainloop API and the time event that
/// offers its write requests.
/// </summary>
/// <param name="handle">The stream's handle, made once.</param>
/// <param name="context">The engine's context.</param>
internal sealed class PulseEngineStreamState(PulseEngineStream handle, nint context)
{
    private GCHandle _self;

    /// <summary>Gets the stream's handle.</summary>
    internal PulseEngineStream Handle { get; } = handle;

    /// <summary>Gets the engine's <c>pa_stream*</c>.</summary>
    internal nint Stream => Handle.Value;

    /// <summary>Gets the engine's context.</summary>
    internal nint Context { get; } = context;

    /// <summary>Gets or sets a value indicating whether the target took the stream at connect.</summary>
    internal bool Taken { get; set; }

    /// <summary>Gets or sets the engine's state callback.</summary>
    internal PulseCallback StateCallback { get; set; }

    /// <summary>Gets or sets the engine's write callback.</summary>
    internal PulseCallback WriteCallback { get; set; }

    /// <summary>Gets or sets the mainloop API whose time event offers write requests, or zero.</summary>
    internal nint Api { get; set; }

    /// <summary>Gets or sets the time event, or zero.</summary>
    internal nint TimeEvent { get; set; }

    /// <summary>Gets the userdata that identifies this stream to its time event, made on first use.</summary>
    internal nint Userdata
    {
        get
        {
            if (!_self.IsAllocated)
            {
                _self = GCHandle.Alloc(this);
            }

            return GCHandle.ToIntPtr(_self);
        }
    }

    /// <summary>Lets go of the time event's userdata, once the time event is freed.</summary>
    internal void Forget()
    {
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}
