// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The GStreamer, appsrc, video, GObject and GLib imports, private members of their owner (the native owner table: these
/// libraries belong to IGstMedia), and the public GObject layouts they take.
/// </summary>
internal sealed partial class GstMedia
{
    /// <summary>Invokes gst_video_info_new.</summary>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstvideo-1.0.so.0", EntryPoint = "gst_video_info_new")]
    private static partial nint GstNewVideoInfo();

    /// <summary>Invokes gst_video_info_free.</summary>
    /// <param name="info">The native info argument.</param>
    [LibraryImport("libgstvideo-1.0.so.0", EntryPoint = "gst_video_info_free")]
    private static partial void GstFreeVideoInfo(nint info);

    /// <summary>Invokes gst_video_info_set_format.</summary>
    /// <param name="info">The native info argument.</param>
    /// <param name="format">The native format argument.</param>
    /// <param name="width">The native width argument.</param>
    /// <param name="height">The native height argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstvideo-1.0.so.0", EntryPoint = "gst_video_info_set_format")]
    private static partial int GstSetVideoFormat(nint info, int format, uint width, uint height);

    /// <summary>Invokes gst_video_format_from_string.</summary>
    /// <param name="format">The native format argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstvideo-1.0.so.0", EntryPoint = "gst_video_format_from_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GstParseVideoFormat(string format);

    /// <summary>Invokes gst_registry_get_feature_list_by_plugin.</summary>
    /// <param name="registry">The native registry argument.</param>
    /// <param name="plugin">The native plugin argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_registry_get_feature_list_by_plugin", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstGetPluginFeatures(nint registry, string plugin);

    /// <summary>Invokes gst_plugin_feature_list_free.</summary>
    /// <param name="list">The native list argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_plugin_feature_list_free")]
    private static partial void GstFreePluginFeatures(nint list);

    /// <summary>Invokes gst_element_factory_get_type.</summary>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_factory_get_type")]
    private static partial nuint GstElementFactoryType();

    /// <summary>Invokes gst_object_get_name.</summary>
    /// <param name="instance">The native instance argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_object_get_name")]
    private static partial nint GstGetObjectName(nint instance);

    /// <summary>Invokes gst_caps_from_string.</summary>
    /// <param name="caps">The native caps argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_caps_from_string", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstCapsFromString(string caps);

    /// <summary>Invokes gst_element_factory_can_sink_all_caps.</summary>
    /// <param name="factory">The native factory argument.</param>
    /// <param name="caps">The native caps argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_factory_can_sink_all_caps")]
    private static partial int GstFactoryAcceptsInput(nint factory, nint caps);

    /// <summary>Invokes gst_element_factory_can_src_any_caps.</summary>
    /// <param name="factory">The native factory argument.</param>
    /// <param name="caps">The native caps argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_factory_can_src_any_caps")]
    private static partial int GstFactoryProducesOutput(nint factory, nint caps);

    /// <summary>Invokes gst_mini_object_unref.</summary>
    /// <param name="instance">The native instance argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_mini_object_unref")]
    private static partial void GstUnrefMiniObject(nint instance);

    /// <summary>Invokes gst_object_ref_sink.</summary>
    /// <param name="instance">The native instance argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_object_ref_sink")]
    private static partial nint GstRefSink(nint instance);

    /// <summary>Invokes gst_element_set_context.</summary>
    /// <param name="element">The native element argument.</param>
    /// <param name="context">The native context argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_set_context")]
    private static partial void GstSetContext(nint element, nint context);

    /// <summary>Invokes gst_query_new_context.</summary>
    /// <param name="type">The native type argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_query_new_context", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstNewContextQuery(string type);

    /// <summary>Invokes gst_element_query.</summary>
    /// <param name="element">The native element argument.</param>
    /// <param name="query">The native query argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_query")]
    private static partial int GstQueryElement(nint element, nint query);

    /// <summary>Invokes gst_query_parse_context.</summary>
    /// <param name="query">The native query argument.</param>
    /// <param name="context">The native context argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_query_parse_context")]
    private static partial void GstParseContextQuery(nint query, out nint context);

    /// <summary>Invokes gst_context_get_structure.</summary>
    /// <param name="context">The native context argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_context_get_structure")]
    private static partial nint GstContextStructure(nint context);

    /// <summary>Invokes gst_structure_get_value.</summary>
    /// <param name="structure">The native structure argument.</param>
    /// <param name="field">The native field argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_structure_get_value", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstStructureValue(nint structure, string field);

    /// <summary>Releases GLib-allocated storage.</summary>
    /// <param name="memory">The allocation.</param>
    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_free")]
    private static partial void GstFree(nint memory);

    /// <summary>Invokes gst_init_check.</summary>
    /// <param name="argc">The native argc argument.</param>
    /// <param name="argv">The native argv argument.</param>
    /// <param name="error">The native error argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_init_check")]
    private static partial int GstInitialize(nint argc, nint argv, out nint error);

    /// <summary>Invokes gst_registry_fork_set_enabled.</summary>
    /// <param name="enabled">The native enabled argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_registry_fork_set_enabled")]
    private static partial void GstSetRegistryFork(int enabled);

    /// <summary>Invokes gst_registry_get.</summary>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_registry_get")]
    private static partial nint GstGetRegistry();

    /// <summary>Invokes gst_registry_scan_path.</summary>
    /// <param name="registry">The native registry argument.</param>
    /// <param name="path">The native path argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_registry_scan_path", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GstScanRegistry(nint registry, string path);

    /// <summary>Invokes gst_element_factory_find.</summary>
    /// <param name="name">The native name argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_factory_find", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstFindElementFactory(string name);

    /// <summary>Loads a factory and returns a separately owned reference.</summary>
    /// <param name="feature">The borrowed factory.</param>
    /// <returns>The loaded factory, or zero.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_plugin_feature_load")]
    private static partial nint GstLoadFeature(nint feature);

    /// <summary>Gets an owned reference to a feature's plugin.</summary>
    /// <param name="feature">The borrowed factory.</param>
    /// <returns>The owned plugin, or zero.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_plugin_feature_get_plugin")]
    private static partial nint GstGetFeaturePlugin(nint feature);

    /// <summary>Gets a filename borrowed from a plugin.</summary>
    /// <param name="plugin">The plugin.</param>
    /// <returns>The borrowed UTF-8 filename.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_plugin_get_filename")]
    private static partial nint GstGetPluginFilename(nint plugin);

    /// <summary>Creates an element from a selected factory.</summary>
    /// <param name="factory">The loaded factory.</param>
    /// <param name="name">The instance name.</param>
    /// <returns>The owned floating element reference, or zero.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_factory_create", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstCreateElement(nint factory, string name);

    /// <summary>Invokes gst_object_unref.</summary>
    /// <param name="instance">The native instance argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_object_unref")]
    private static partial void GstUnref(nint instance);

    /// <summary>Invokes g_error_free.</summary>
    /// <param name="error">The native error argument.</param>
    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_error_free")]
    private static partial void GstFreeError(nint error);

    /// <summary>Invokes gst_pipeline_new.</summary>
    /// <param name="name">The native name argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_pipeline_new", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GstNewPipeline(string name);

    /// <summary>Invokes gst_bin_add.</summary>
    /// <param name="pipeline">The native pipeline argument.</param>
    /// <param name="element">The native element argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_bin_add")]
    private static partial int GstAddElement(nint pipeline, nint element);

    /// <summary>Invokes gst_element_link.</summary>
    /// <param name="source">The native source argument.</param>
    /// <param name="destination">The native destination argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_link")]
    private static partial int GstLink(nint source, nint destination);

    /// <summary>Invokes gst_element_set_state.</summary>
    /// <param name="element">The native element argument.</param>
    /// <param name="state">The native state argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_set_state")]
    private static partial int GstSetState(nint element, int state);

    /// <summary>Invokes gst_element_get_state.</summary>
    /// <param name="element">The native element argument.</param>
    /// <param name="state">The native state argument.</param>
    /// <param name="pending">The native pending argument.</param>
    /// <param name="timeout">The native timeout argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_get_state")]
    private static partial int GstGetState(nint element, out int state, out int pending, ulong timeout);

    /// <summary>Invokes gst_element_get_bus.</summary>
    /// <param name="element">The native element argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_element_get_bus")]
    private static partial nint GstGetBus(nint element);

    /// <summary>Invokes gst_bus_timed_pop_filtered.</summary>
    /// <param name="bus">The native bus argument.</param>
    /// <param name="timeout">The native timeout argument.</param>
    /// <param name="types">The native types argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_bus_timed_pop_filtered")]
    private static partial nint GstPopBus(nint bus, ulong timeout, uint types);

    /// <summary>Invokes gst_message_parse_error.</summary>
    /// <param name="message">The native message argument.</param>
    /// <param name="error">The native error argument.</param>
    /// <param name="debug">The native debug argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_message_parse_error")]
    private static partial void GstParseError(nint message, out nint error, out nint debug);

    /// <summary>Invokes gst_buffer_new.</summary>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_buffer_new")]
    private static partial nint GstNewBuffer();

    /// <summary>Invokes gst_buffer_new_allocate.</summary>
    /// <param name="allocator">The native allocator argument, or zero for the default.</param>
    /// <param name="size">The native size argument.</param>
    /// <param name="parameters">The native allocation parameters argument, or zero.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_buffer_new_allocate")]
    private static partial nint GstNewAllocatedBuffer(nint allocator, nuint size, nint parameters);

    /// <summary>Invokes gst_buffer_fill.</summary>
    /// <param name="buffer">The native buffer argument.</param>
    /// <param name="offset">The native offset argument.</param>
    /// <param name="source">The samples copied from; the generated marshaller pins them for the call only.</param>
    /// <param name="size">The native size argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_buffer_fill")]
    private static partial nuint GstFillBuffer(nint buffer, nuint offset, ReadOnlySpan<float> source, nuint size);

    /// <summary>Invokes gst_buffer_append_memory.</summary>
    /// <param name="buffer">The native buffer argument.</param>
    /// <param name="memory">The native memory argument.</param>
    [LibraryImport("libgstreamer-1.0.so.0", EntryPoint = "gst_buffer_append_memory")]
    private static partial void GstAppendMemory(nint buffer, nint memory);

    /// <summary>Invokes gst_app_src_set_caps.</summary>
    /// <param name="source">The native source argument.</param>
    /// <param name="caps">The native caps argument.</param>
    [LibraryImport("libgstapp-1.0.so.0", EntryPoint = "gst_app_src_set_caps")]
    private static partial void GstSetSourceCaps(nint source, nint caps);

    /// <summary>Invokes gst_app_src_get_current_level_buffers.</summary>
    /// <param name="source">The native source argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstapp-1.0.so.0", EntryPoint = "gst_app_src_get_current_level_buffers")]
    private static partial ulong GstQueuedBuffers(nint source);

    /// <summary>Invokes gst_app_src_push_buffer.</summary>
    /// <param name="source">The native source argument.</param>
    /// <param name="buffer">The native buffer argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstapp-1.0.so.0", EntryPoint = "gst_app_src_push_buffer")]
    private static partial int GstPushBuffer(nint source, nint buffer);

    /// <summary>Invokes gst_app_src_end_of_stream.</summary>
    /// <param name="source">The native source argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstapp-1.0.so.0", EntryPoint = "gst_app_src_end_of_stream")]
    private static partial int GstEndStream(nint source);

    /// <summary>Invokes g_type_check_instance_is_a.</summary>
    /// <param name="instance">The native instance argument.</param>
    /// <param name="type">The native type argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_type_check_instance_is_a")]
    private static partial int GObjectIsInstance(nint instance, nuint type);

    /// <summary>Invokes g_object_class_find_property.</summary>
    /// <param name="objectClass">The native objectClass argument.</param>
    /// <param name="name">The native name argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_class_find_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GObjectFindProperty(nint objectClass, string name);

    /// <summary>Invokes g_value_init.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="type">The native type argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_init")]
    private static partial nint GObjectInitializeValue(ref GObjectValue value, nuint type);

    /// <summary>Invokes g_value_unset.</summary>
    /// <param name="value">The native value argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_unset")]
    private static partial void GObjectUnsetValue(ref GObjectValue value);

    /// <summary>Invokes g_object_get_property.</summary>
    /// <param name="instance">The native instance argument.</param>
    /// <param name="name">The native name argument.</param>
    /// <param name="value">The native value argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_get_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void GObjectGetProperty(nint instance, string name, ref GObjectValue value);

    /// <summary>Invokes g_value_get_uint.</summary>
    /// <param name="value">The native value argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_get_uint")]
    private static partial uint GObjectGetUInt(in GObjectValue value);

    /// <summary>Invokes g_value_get_object.</summary>
    /// <param name="value">The native value argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_get_object")]
    private static partial nint GObjectGetObject(nint value);

    /// <summary>Invokes g_type_fundamental.</summary>
    /// <param name="type">The native type argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_type_fundamental")]
    private static partial nuint GObjectFundamentalType(nuint type);

    /// <summary>Invokes g_object_set_property.</summary>
    /// <param name="instance">The native instance argument.</param>
    /// <param name="name">The native name argument.</param>
    /// <param name="value">The native value argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_set_property", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void GObjectSetProperty(nint instance, string name, in GObjectValue value);

    /// <summary>Invokes g_value_set_int.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="item">The native item argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_int")]
    private static partial void GObjectSetInt(ref GObjectValue value, int item);

    /// <summary>Invokes g_value_set_int with a file descriptor: the generated marshaller passes the owning handle's
    /// descriptor and holds a reference to the handle for the call. A gint argument takes the register's low 32 bits on
    /// both supported ABIs (System V x86-64, AAPCS64), and a descriptor always fits them.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="descriptor">The open file.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_int")]
    private static partial void GObjectSetDescriptor(ref GObjectValue value, SafeFileHandle descriptor);

    /// <summary>Invokes g_value_set_uint.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="item">The native item argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_uint")]
    private static partial void GObjectSetUInt(ref GObjectValue value, uint item);

    /// <summary>Invokes g_value_set_uint64.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="item">The native item argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_uint64")]
    private static partial void GObjectSetUInt64(ref GObjectValue value, ulong item);

    /// <summary>Invokes g_value_set_boolean.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="item">The native item argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_boolean")]
    private static partial void GObjectSetBoolean(ref GObjectValue value, int item);

    /// <summary>Invokes g_value_set_enum.</summary>
    /// <param name="value">The native value argument.</param>
    /// <param name="item">The native item argument.</param>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_value_set_enum")]
    private static partial void GObjectSetEnum(ref GObjectValue value, int item);

    /// <summary>Invokes g_param_value_validate.</summary>
    /// <param name="parameter">The native parameter argument.</param>
    /// <param name="value">The native value argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_param_value_validate")]
    private static partial int GObjectValidateValue(nint parameter, ref GObjectValue value);

    /// <summary>Invokes g_param_values_cmp.</summary>
    /// <param name="parameter">The native parameter argument.</param>
    /// <param name="first">The native first argument.</param>
    /// <param name="second">The native second argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_param_values_cmp")]
    private static partial int GObjectCompareValues(nint parameter, in GObjectValue first, in GObjectValue second);

    /// <summary>Provides the public GValue storage layout without inspecting its opaque payload.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GObjectValue
    {
        /// <summary>The value's GType.</summary>
        internal nuint Type;

        /// <summary>The first opaque payload union.</summary>
        internal ulong First;

        /// <summary>The second opaque payload union.</summary>
        internal ulong Second;
    }

    /// <summary>Matches the public GParamSpec header preceding private fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GObjectParamSpecHeader
    {
        /// <summary>The GTypeInstance class pointer.</summary>
        internal nint Class;

        /// <summary>The interned property name.</summary>
        internal nint Name;

        /// <summary>The GParamFlags.</summary>
        internal uint Flags;

        /// <summary>The property's GType.</summary>
        internal nuint ValueType;

        /// <summary>The owner's GType.</summary>
        internal nuint OwnerType;
    }
}
