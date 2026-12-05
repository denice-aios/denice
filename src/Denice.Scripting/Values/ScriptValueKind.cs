// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Values;

/// <summary>What a script value is.</summary>
public enum ScriptValueKind
{
    /// <summary>Text, such as <c>macos</c> or <c>"Software drawing"</c>.</summary>
    Text,

    /// <summary>A number, such as <c>4</c> or <c>2.5</c>.</summary>
    Number,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Truth,

    /// <summary>A list of values, such as a fact with more than one of something.</summary>
    List,

    /// <summary>A record of named values, such as one item of a list fact.</summary>
    Record,
}
