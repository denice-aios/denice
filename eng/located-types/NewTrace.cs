// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>A <c>new</c> of a Denice class or struct written outside a <c>Register</c> method.</summary>
/// <param name="Owner">The metadata name of the nearest enclosing type declaration.</param>
/// <param name="Member">The enclosing member's name.</param>
/// <param name="Made">The metadata name of the type made.</param>
/// <param name="Site">The file and line of the <c>new</c>.</param>
internal sealed record NewTrace(string Owner, string Member, string Made, string Site);
