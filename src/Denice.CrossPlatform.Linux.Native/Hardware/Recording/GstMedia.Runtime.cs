// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The packaged media runtime part of <see cref="GstMedia"/>: loads the published media prefix (the import resolver serves
/// this assembly's GStreamer imports), initializes GStreamer and creates elements only from their packaged plugins.
/// </summary>
internal sealed partial class GstMedia
{
    private readonly System.Threading.Lock _gate = new();
    private string _baseDirectory = string.Empty;
    private bool _initialized;

    /// <summary><c>gboolean gst_is_initialized(void)</c>.</summary>
    /// <returns>Nonzero when GStreamer is initialized.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IsInitializedFunction();

    /// <inheritdoc />
    public void Initialize(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        if (!baseDirectory.StartsWith('/'))
        {
            throw new ArgumentException("The published Linux directory must be absolute.", nameof(baseDirectory));
        }

        lock (_gate)
        {
            if (_initialized)
            {
                return;
            }

            // This assembly's import resolver and GStreamer are process-wide; this owner's state is not. An owner that
            // finds the packaged GStreamer already initialized in the process (an earlier owner's work, such as
            // production's before a test layer's freshly registered platform) adopts the prefix and initializes nothing:
            // the resolver is already installed, and setting it again would throw.
            _baseDirectory = baseDirectory;
            if (PackagedRuntimeInitialized(baseDirectory))
            {
                _initialized = true;
                return;
            }

            NativeLibrary.SetDllImportResolver(typeof(GstMedia).Assembly, ResolveLibrary);

            // The media prefix carries no subprocess scanner. Scan its plugins
            // inside this process, with the same relocated library closure.
            GstSetRegistryFork(0);
            if (InitializeNative(out nint error) == 0)
            {
                throw ReadError(error, "GStreamer initialization failed.");
            }

            string plugins = MediaLibrary(_baseDirectory, "gstreamer-1.0");

            // False means unchanged, including an already-current registry.
            _ = GstScanRegistry(GstGetRegistry(), plugins);

            _initialized = true;
        }
    }

    /// <summary>
    /// Asks the packaged GStreamer library itself (<c>gst_is_initialized</c>, loaded by its path so no import resolver is
    /// involved) whether the process already initialized it.
    /// </summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    /// <returns>Whether GStreamer is initialized in this process.</returns>
    private static bool PackagedRuntimeInitialized(string baseDirectory)
    {
        nint library = NativeLibrary.Load(MediaLibrary(baseDirectory, "libgstreamer-1.0.so.0"));
        try
        {
            return Marshal.GetDelegateForFunctionPointer<IsInitializedFunction>(NativeLibrary.GetExport(library, "gst_is_initialized"))() != 0;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>A path under the packaged media prefix's <c>lib</c> folder.</summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    /// <param name="name">The library, or folder, under <c>media/lib</c>.</param>
    /// <returns>Its absolute path.</returns>
    private static string MediaLibrary(string baseDirectory, string name) => Path.Combine(baseDirectory, "media", "lib", name);

    /// <summary>Reads and frees a GLib error returned by a native operation.</summary>
    /// <param name="error">The owned GError pointer, or zero.</param>
    /// <param name="fallback">The message when native details are unavailable.</param>
    /// <returns>The operation failure.</returns>
    private static InvalidOperationException ReadError(nint error, string fallback) => new(ReadErrorText(error) ?? fallback);

    /// <summary>Reads and frees a GLib error's message.</summary>
    /// <param name="error">The owned GError pointer, or zero.</param>
    /// <returns>The message, or <see langword="null"/> when there is no error or it carries no message.</returns>
    private static string? ReadErrorText(nint error)
    {
        if (error == 0)
        {
            return null;
        }

        try
        {
            // GError: GQuark (uint32), code (int32), message (pointer).
            return Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8));
        }
        finally
        {
            GstFreeError(error);
        }
    }

    // gst_init_check(int* argc, char*** argv, GError**): the three arguments and the argv cell live in unmanaged memory
    // written with Marshal, so no unsafe code is needed; GStreamer copies what it keeps before returning.
    private static int InitializeNative(out nint error)
    {
        string[] arguments = ["denice", "--gst-disable-registry-update", "--gst-disable-registry-fork"];
        nint[] strings = new nint[arguments.Length];
        nint argv = Marshal.AllocHGlobal(nint.Size * (arguments.Length + 1));
        nint argvCell = Marshal.AllocHGlobal(nint.Size);
        nint argc = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            for (int index = 0; index < arguments.Length; index++)
            {
                strings[index] = Marshal.StringToCoTaskMemUTF8(arguments[index]);
                Marshal.WriteIntPtr(argv, index * nint.Size, strings[index]);
            }

            Marshal.WriteIntPtr(argv, arguments.Length * nint.Size, 0);
            Marshal.WriteIntPtr(argvCell, argv);
            Marshal.WriteInt32(argc, arguments.Length);
            return GstInitialize(argc, argvCell, out error);
        }
        finally
        {
            Marshal.FreeHGlobal(argc);
            Marshal.FreeHGlobal(argvCell);
            Marshal.FreeHGlobal(argv);
            foreach (nint value in strings)
            {
                Marshal.FreeCoTaskMem(value);
            }
        }
    }

    /// <summary>Creates an element only from its expected packaged plugin.</summary>
    /// <param name="factoryName">The exact selected element factory.</param>
    /// <param name="pluginFilename">The expected plugin basename in the packaged prefix.</param>
    /// <param name="instanceName">The pipeline instance name.</param>
    /// <returns>The owned floating element reference.</returns>
    private nint CreatePackagedElement(string factoryName, string pluginFilename, string instanceName)
    {
        ArgumentException.ThrowIfNullOrEmpty(factoryName);
        ArgumentException.ThrowIfNullOrEmpty(pluginFilename);
        ArgumentException.ThrowIfNullOrEmpty(instanceName);
        if (!string.Equals(Path.GetFileName(pluginFilename), pluginFilename, StringComparison.Ordinal))
        {
            throw new ArgumentException("The expected plugin must be a basename.", nameof(pluginFilename));
        }

        lock (_gate)
        {
            if (!_initialized)
            {
                throw new InvalidOperationException("Initialize packaged GStreamer before creating elements.");
            }

            nint factory = GstFindElementFactory(factoryName);
            if (factory == 0)
            {
                throw new NotSupportedException("The packaged GStreamer runtime has no usable " + factoryName + " factory.");
            }

            nint loaded = 0;
            try
            {
                RequirePackagedPlugin(factory, factoryName, pluginFilename);
                loaded = GstLoadFeature(factory);
                if (loaded == 0)
                {
                    throw new NotSupportedException("GStreamer could not load the packaged " + factoryName + " factory.");
                }

                RequirePackagedPlugin(loaded, factoryName, pluginFilename);
                nint element = GstCreateElement(loaded, instanceName);
                return element != 0 ? element : throw new NotSupportedException("GStreamer could not create " + factoryName + ".");
            }
            finally
            {
                if (loaded != 0)
                {
                    GstUnref(loaded);
                }

                GstUnref(factory);
            }
        }
    }

    private void RequirePackagedPlugin(nint factory, string factoryName, string pluginFilename)
    {
        nint plugin = GstGetFeaturePlugin(factory);
        if (plugin == 0)
        {
            throw new NotSupportedException("GStreamer cannot identify the plugin for " + factoryName + ".");
        }

        try
        {
            string? actual = Marshal.PtrToStringUTF8(GstGetPluginFilename(plugin));
            string expected = Path.Combine(MediaLibrary(_baseDirectory, "gstreamer-1.0"), pluginFilename);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                throw new NotSupportedException("GStreamer selected " + factoryName + " outside its expected packaged plugin: " + actual);
            }
        }
        finally
        {
            GstUnref(plugin);
        }
    }

    private nint ResolveLibrary(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name is "libgstreamer-1.0.so.0" or "libgstapp-1.0.so.0" or "libgstvideo-1.0.so.0"
            or "libgstgl-1.0.so.0" or "libgstcuda-1.0.so.0" or "libglib-2.0.so.0" or "libgobject-2.0.so.0")
        {
            return NativeLibrary.Load(MediaLibrary(_baseDirectory, name), assembly, searchPath);
        }

        return 0;
    }
}
