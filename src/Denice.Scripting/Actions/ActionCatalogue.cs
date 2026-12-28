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
/// <see cref="Actions"/>. A native test fixture's own action (<c>fixture.wait</c>) is never in it: the test side makes its
/// own list from these actions and its own, and builds its engine over that list.
/// </summary>
internal sealed class ActionCatalogue
{
    private readonly FrozenDictionary<string, ScriptAction> _actions;

    /// <summary>Initializes a new instance of the <see cref="ActionCatalogue"/> class over the given actions.</summary>
    /// <param name="actions">The actions, each named once.</param>
    internal ActionCatalogue(IEnumerable<ScriptAction> actions) =>
        _actions = actions.ToFrozenDictionary(action => action.Name, StringComparer.Ordinal);

    /// <summary>Makes the list: every action Denice offers a script.</summary>
    /// <returns>The list.</returns>
    internal static ActionCatalogue Create() => new(Actions());

    /// <summary>Gets every action Denice offers a script, the production list's actions.</summary>
    /// <returns>The actions.</returns>
    internal static IEnumerable<ScriptAction> Actions() =>
        DiagnosticsActions.Actions()
            .Concat(TimingActions.Actions())
            .Concat(PauseActions.Actions())
            .Concat(ComponentActions.Actions())
            .Concat(ApplicationActions.Actions())
            .Concat(AudioActions.Actions())
            .Concat(OrbActions.Actions());

    /// <summary>Finds an action by name.</summary>
    /// <param name="name">The name, such as <c>diagnostics.show</c>.</param>
    /// <returns>The action, or <see langword="null"/> when there is none.</returns>
    internal ScriptAction? Find(string name) => _actions.GetValueOrDefault(name);
}
