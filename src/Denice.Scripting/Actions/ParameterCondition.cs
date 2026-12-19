// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Actions;

/// <summary>
/// The one word of another parameter a parameter goes only with, such as <c>card: message</c> for <c>message</c>.
/// </summary>
/// <param name="Parameter">The other parameter's name.</param>
/// <param name="Word">The word, as the script writes it.</param>
/// <param name="Value">The value the other parameter takes for the word.</param>
internal sealed record ParameterCondition(string Parameter, string Word, object Value)
{
    /// <summary>Gets the condition as a message writes it, as in the script after <c>with</c>: <c>with card: message</c>.</summary>
    internal string With => $"with {Parameter}: {Word}";
}
