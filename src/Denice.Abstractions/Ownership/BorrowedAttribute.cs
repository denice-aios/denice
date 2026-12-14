// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Ownership;

/// <summary>
/// Marks a parameter whose disposable argument stays with the caller, where DN0109's default (the .NET flow CA2000
/// followed) is wrong. On a parameter, the method that declares it only borrows what it is given: a caller that passes an
/// object here still owns it and disposes it, and the method itself does not own it. Used only where the default decides
/// ownership the wrong way.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class BorrowedAttribute : Attribute
{
}
