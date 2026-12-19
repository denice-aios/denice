// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>A type declared in source: a class, struct, record, interface, enum or delegate.</summary>
/// <param name="Assembly">The assembly that declares it.</param>
/// <param name="Name">Its metadata name.</param>
/// <param name="Namespace">Its namespace (<c>-</c> for the global namespace).</param>
/// <param name="Kind"><c>class</c>, <c>sealed</c>, <c>abstract</c>, <c>static</c>, <c>struct</c>, <c>record</c>,
/// <c>record-struct</c>, <c>interface</c>, <c>enum</c> or <c>delegate</c>.</param>
/// <param name="Site">The file and line of its first declaration.</param>
/// <param name="Base">Its base class's metadata name when that is a Denice class, else <see langword="null"/>.</param>
/// <param name="Derives">Every base class, nearest first (<c>System.Object</c>, <c>System.ValueType</c>,
/// <c>System.Enum</c> and <c>System.MulticastDelegate</c> left out), joined by <c>;</c>.</param>
/// <param name="Implements">Every interface it implements, its bases' included, joined by <c>;</c>.</param>
/// <param name="Attributes">The attributes applied to it, joined by <c>;</c>.</param>
/// <param name="HandleBase">The base that makes it a <c>SafeHandle</c> or <c>CriticalHandle</c> (the one definition of
/// native's <c>IsSafeHandle</c>), else <see langword="null"/>.</param>
internal sealed record TypeTrace(string Assembly, string Name, string Namespace, string Kind, string Site, string? Base, string Derives, string Implements, string Attributes, string? HandleBase);
