// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace Denice.Scripting.Actions;

/// <summary>
/// The one closed list of actions a script may call. Every action comes from here and nowhere else. Tim: "All major
/// Denice API calls MUST be available here that has to be a rule." (the check that enforces it comes once the major
/// calls are named: "A for now, I'll come up with a better system later."). A new action is added in
/// <see cref="Create"/>.
/// </summary>
internal sealed class ActionCatalogue
{
    private readonly FrozenDictionary<string, ScriptAction> _actions;

    private ActionCatalogue(IEnumerable<ScriptAction> actions) =>
        _actions = actions.ToFrozenDictionary(action => action.Name, StringComparer.Ordinal);

    /// <summary>Makes the list: every action Denice offers a script.</summary>
    /// <returns>The list.</returns>
    internal static ActionCatalogue Create() =>
        new(DiagnosticsActions.Actions()
            .Concat(TimingActions.Actions())
            .Concat(PauseActions.Actions())
            .Concat(WebEngineGraphicsActions.Actions())
            .Concat(ApplicationActions.Actions())
            .Concat(AudioActions.Actions()));

    /// <summary>
    /// Gets this list with more actions: a native test fixture's own (<see cref="FixtureActions"/>), which the production
    /// list never has.
    /// </summary>
    /// <param name="actions">The actions to add, none named as one already listed.</param>
    /// <returns>The longer list.</returns>
    internal ActionCatalogue With(params IEnumerable<ScriptAction> actions) => new(_actions.Values.Concat(actions));

    /// <summary>Finds an action by name.</summary>
    /// <param name="name">The name, such as <c>diagnostics.show</c>.</param>
    /// <returns>The action, or <see langword="null"/> when there is none.</returns>
    internal ScriptAction? Find(string name) => _actions.GetValueOrDefault(name);
}
