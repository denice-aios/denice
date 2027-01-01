// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Scripting.Actions;

/// <summary>
/// What refuses a parameter an action names only to refuse (<see cref="ActionParameter.Refusing"/>): another parameter of the
/// action, whose value gives the reason, such as the camera of <c>orb.camera</c> for <c>move:</c>.
/// </summary>
/// <param name="By">The other parameter's name.</param>
/// <param name="Reason">The reason for the other parameter's value.</param>
internal sealed record RefusedParameter(string By, Func<object?, string> Reason);
