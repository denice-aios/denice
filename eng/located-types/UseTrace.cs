// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>A call on I/O or native code.</summary>
/// <param name="Owner">The metadata name of the nearest enclosing type declaration.</param>
/// <param name="Member">The enclosing member's name.</param>
/// <param name="Kind"><c>file</c>, <c>network</c>, <c>process</c>, <c>thread</c>, <c>native</c>, <c>environment</c> or
/// <c>console</c>.</param>
/// <param name="Target">The member called.</param>
/// <param name="InRegister">Whether the call is written inside a <c>Register</c> method.</param>
/// <param name="Site">The file and line of the call.</param>
internal sealed record UseTrace(string Owner, string Member, string Kind, string Target, bool InRegister, string Site);
