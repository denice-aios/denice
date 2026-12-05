// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>An error envelope's content: a stable code from <see cref="MessageFaults"/> and a sentence for the log.</summary>
/// <param name="Code">The code.</param>
/// <param name="Message">What went wrong, in words.</param>
public sealed record MessageFault(string Code, string Message);
