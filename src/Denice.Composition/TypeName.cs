// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;

namespace Denice.Composition;

/// <summary>
/// The short name a problem uses for a service type, as written in code: <c>IWin32Window</c>,
/// <c>IReadOnlyList&lt;String&gt;</c>.
/// </summary>
internal static class TypeName
{
    /// <summary>
    /// Names a type.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>Its short name, with any generic arguments.</returns>
    internal static string Of(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        // A generic type's own name carries its arity (List`1); a type nested in a generic one carries none.
        int arity = type.Name.IndexOf('`', StringComparison.Ordinal);
        string name = arity < 0 ? type.Name : type.Name[..arity];
        return name + "<" + string.Join(", ", type.GetGenericArguments().Select(Of)) + ">";
    }
}
