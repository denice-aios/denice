// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Proof only (DeniceAudioRedirectionProof): the libpulse imports of the proof's private speech sink, its module
/// management and its monitor capture. Normal builds do not compile them.
/// </summary>
internal static unsafe partial class PulseNative
{
    /// <summary>PA_OPERATION_RUNNING.</summary>
    internal const int OperationRunning = 0;

    private const string Pulse = "libpulse.so.0";

    /// <summary>Calls pa_context_load_module in DENICE's own libpulse.</summary>
    /// <param name="context">The context.</param>
    /// <param name="name">The name.</param>
    /// <param name="argument">The argument.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="userdata">The userdata.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_context_load_module", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint ContextLoadModule(nint context, string name, string argument, nint callback, nint userdata);

    /// <summary>Calls pa_context_unload_module in DENICE's own libpulse.</summary>
    /// <param name="context">The context.</param>
    /// <param name="index">The index.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="userdata">The userdata.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_context_unload_module")]
    internal static partial nint ContextUnloadModule(nint context, uint index, nint callback, nint userdata);

    /// <summary>Calls pa_context_get_module_info_list in DENICE's own libpulse.</summary>
    /// <param name="context">The context.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="userdata">The userdata.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_context_get_module_info_list")]
    internal static partial nint ContextGetModuleInfoList(nint context, nint callback, nint userdata);

    /// <summary>Calls pa_stream_set_read_callback in DENICE's own libpulse.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="callback">The callback.</param>
    /// <param name="userdata">The userdata.</param>
    [LibraryImport(Pulse, EntryPoint = "pa_stream_set_read_callback")]
    internal static partial void StreamSetReadCallback(nint stream, nint callback, nint userdata);

    /// <summary>Calls pa_stream_connect_record in DENICE's own libpulse.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="device">The device.</param>
    /// <param name="attributes">The attributes.</param>
    /// <param name="flags">The flags.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_stream_connect_record", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int StreamConnectRecord(nint stream, string device, PulseBufferAttributes* attributes, uint flags);

    /// <summary>Calls pa_stream_peek in DENICE's own libpulse.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="data">The data.</param>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_stream_peek")]
    internal static partial int StreamPeek(nint stream, nint* data, nuint* bytes);

    /// <summary>Calls pa_stream_drop in DENICE's own libpulse.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_stream_drop")]
    internal static partial int StreamDrop(nint stream);

    /// <summary>Calls pa_operation_get_state in DENICE's own libpulse.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The result.</returns>
    [LibraryImport(Pulse, EntryPoint = "pa_operation_get_state")]
    internal static partial int OperationGetState(nint operation);

    /// <summary>Calls pa_operation_unref in DENICE's own libpulse.</summary>
    /// <param name="operation">The operation.</param>
    [LibraryImport(Pulse, EntryPoint = "pa_operation_unref")]
    internal static partial void OperationUnref(nint operation);
}
