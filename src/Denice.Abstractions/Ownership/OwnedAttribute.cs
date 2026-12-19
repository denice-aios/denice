// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Ownership;

/// <summary>
/// Marks a parameter whose disposable argument changes owner, where DN0109's default (the .NET flow CA2000 followed) is
/// wrong. On a parameter, the method that declares it owns what it is given: a caller that passes an object here has
/// handed it over and no longer disposes it, and the method itself must dispose it or pass it on. Used only where the
/// default decides ownership the wrong way. On a P/Invoke's result (<c>[return: Owned]</c>) or <c>out</c> parameter, the
/// native value the call hands back is created by the call and owned by its caller: only a P/Invoke marked so is a native
/// creation.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = false, Inherited = false)]
public sealed class OwnedAttribute : Attribute
{
}
