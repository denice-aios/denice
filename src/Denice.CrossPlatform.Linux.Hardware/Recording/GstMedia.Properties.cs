// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>The GObject property part of <see cref="GstMedia"/>: checks native property types, ranges and applied values before
/// media processing begins.</summary>
internal sealed partial class GstMedia
{
    private delegate void ValueSetter<in T>(ref GObjectValue value, T item);

    /// <summary>Sets and checks an integer property.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="item">The requested value.</param>
    private static void PropertySetInt(nint instance, string name, int item) => PropertySet(instance, name, item, 24, GObjectSetInt);

    /// <summary>Sets and checks an unsigned integer property.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="item">The requested value.</param>
    private static void PropertySetUInt(nint instance, string name, uint item) => PropertySet(instance, name, item, 28, GObjectSetUInt);

    /// <summary>Sets and checks an unsigned 64-bit property.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="item">The requested value.</param>
    private static void PropertySetUInt64(nint instance, string name, ulong item) => PropertySet(instance, name, item, 44, GObjectSetUInt64);

    /// <summary>Sets and checks a boolean property.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="item">The requested value.</param>
    private static void PropertySetBoolean(nint instance, string name, bool item) => PropertySet(instance, name, item ? 1 : 0, 20, GObjectSetBoolean);

    /// <summary>Sets and checks an enum property using its actual registered GType.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="item">The requested enum value.</param>
    private static void PropertySetEnum(nint instance, string name, int item) => PropertySet(instance, name, item, 48, GObjectSetEnum);

    /// <summary>Reads an unsigned property, optionally requiring a fixed device association.</summary>
    /// <param name="instance">The native object.</param>
    /// <param name="name">The property.</param>
    /// <param name="requireReadOnly">Whether writable device selectors are rejected.</param>
    /// <returns>The property value, or null for an incompatible property.</returns>
    private static uint? PropertyReadUInt(nint instance, string name, bool requireReadOnly)
    {
        nint parameter = PropertyFind(instance, name);
        if (parameter == 0)
        {
            return null;
        }

        var header = Marshal.PtrToStructure<GObjectParamSpecHeader>(parameter);
        if (header.ValueType != 28 || (header.Flags & 1) == 0 || (requireReadOnly && (header.Flags & 2) != 0))
        {
            return null;
        }

        GObjectValue value = default;
        _ = GObjectInitializeValue(ref value, header.ValueType);
        try
        {
            GObjectGetProperty(instance, name, ref value);
            return GObjectGetUInt(in value);
        }
        finally
        {
            GObjectUnsetValue(ref value);
        }
    }

    private static nint PropertyFind(nint instance, string name) => GObjectFindProperty(Marshal.ReadIntPtr(instance), name);

    private static void PropertySet<T>(nint instance, string name, T item, nuint fundamental, ValueSetter<T> setter)
    {
        nint parameter = PropertyFind(instance, name);
        if (parameter == 0)
        {
            throw new NotSupportedException("The selected media element has no " + name + " property.");
        }

        var header = Marshal.PtrToStructure<GObjectParamSpecHeader>(parameter);
        if ((header.Flags & 3) != 3 || (header.Flags & 8) != 0 || GObjectFundamentalType(header.ValueType) != fundamental)
        {
            throw new NotSupportedException("The media property has incompatible type or access: " + name);
        }

        GObjectValue value = default;
        GObjectValue actual = default;
        _ = GObjectInitializeValue(ref value, header.ValueType);
        _ = GObjectInitializeValue(ref actual, header.ValueType);
        try
        {
            setter(ref value, item);
            if (GObjectValidateValue(parameter, ref value) != 0)
            {
                throw new NotSupportedException("The requested media property is out of range: " + name);
            }

            GObjectSetProperty(instance, name, in value);
            GObjectGetProperty(instance, name, ref actual);
            if (GObjectCompareValues(parameter, in value, in actual) != 0)
            {
                throw new InvalidOperationException("The selected media element did not apply " + name + ".");
            }
        }
        finally
        {
            GObjectUnsetValue(ref actual);
            GObjectUnsetValue(ref value);
        }
    }
}
