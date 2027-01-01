// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>A <c>ServiceLookup.Get&lt;T&gt;()</c> or <c>ServiceLookup.All&lt;T&gt;()</c> call.</summary>
/// <param name="Owner">The metadata name of the nearest enclosing type declaration.</param>
/// <param name="Member">The enclosing member's name.</param>
/// <param name="Requested">The metadata name of <c>T</c>.</param>
/// <param name="IsAll">Whether the call is <c>All</c>.</param>
/// <param name="InRegister">Whether the call is written inside a <c>Register</c> method.</param>
/// <param name="Site">The file and line of the call.</param>
internal sealed record LookupTrace(string Owner, string Member, string Requested, bool IsAll, bool InRegister, string Site);
