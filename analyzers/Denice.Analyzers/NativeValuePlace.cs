// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>Where a native value appears in a declaration, as the native-value confinement rule (DN0113) names it.</summary>
internal enum NativeValuePlace
{
    /// <summary>A declared field.</summary>
    Field,

    /// <summary>A property or indexer: its type or an indexer parameter.</summary>
    Property,

    /// <summary>A parameter of a method, constructor, operator or delegate.</summary>
    Parameter,

    /// <summary>The return type of a method, operator or delegate.</summary>
    Return,

    /// <summary>Any member, parameter or base type of a record.</summary>
    Record,

    /// <summary>Any member of an interface.</summary>
    InterfaceMember,

    /// <summary>A base type or implemented interface (for example <c>Handle&lt;nint&gt;</c>).</summary>
    BaseType,
}
