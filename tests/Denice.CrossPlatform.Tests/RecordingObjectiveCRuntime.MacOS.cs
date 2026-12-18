// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A fake Objective-C runtime made with <see cref="DispatchProxy.Create{T, TProxy}"/>: it records each call by method name
/// and answers zero, so a test sees which runtime a native owner used without touching the real one.
/// </summary>
public class RecordingObjectiveCRuntime : DispatchProxy
{
    /// <summary>Gets the calls made, by method name, in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        Calls.Add(targetMethod.Name);
        return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
    }
}
