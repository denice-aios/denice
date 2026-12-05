// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>The side of the core↔screen channel a message comes from.</summary>
public enum MessageSide
{
    /// <summary>The core: Denice's .NET side, which owns every rule and every piece of state.</summary>
    Core,

    /// <summary>The screen: the application page, which draws what the core sends and reports what the user does.</summary>
    Screen,
}
