// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A fake of any interface made with <see cref="DispatchProxy.Create{T, TProxy}"/>: it records each call, by method name
/// and arguments, and answers what <see cref="Answer"/> says (zero, false or null when it says nothing), so a test sees
/// exactly what a native owner asked of it without touching the real native code.
/// </summary>
public class RecordingFake : DispatchProxy
{
    /// <summary>Gets the calls made, in order.</summary>
    internal List<RecordedCall> Calls { get; } = [];

    /// <summary>Gets or sets what a call answers, given the method's name and its arguments; null for the default.</summary>
    internal Func<string, object?[], object?> Answer { get; set; } = (_, _) => null;

    /// <summary>Gets the arguments of every call to a method, in order.</summary>
    /// <param name="name">The method's name.</param>
    /// <returns>Each call's arguments.</returns>
    internal IEnumerable<object?[]> CallsTo(string name) => Calls.Where(call => string.Equals(call.Name, name, StringComparison.Ordinal)).Select(call => call.Arguments);

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        object?[] arguments = args ?? [];
        Calls.Add(new RecordedCall(targetMethod.Name, arguments));
        Type returned = targetMethod.ReturnType;
        return Answer(targetMethod.Name, arguments) ?? (returned.IsValueType && returned != typeof(void) ? Activator.CreateInstance(returned) : null);
    }

    /// <summary>One call a <see cref="RecordingFake"/> recorded.</summary>
    /// <param name="Name">The method's name.</param>
    /// <param name="Arguments">Its arguments.</param>
    internal sealed record RecordedCall(string Name, object?[] Arguments);
}
