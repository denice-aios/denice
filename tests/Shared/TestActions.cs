// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Denice.Scripting.Actions;

namespace Denice.Tests.Shared;

/// <summary>
/// A test's action list: the production list's actions with the test's own added, such as the native fixtures'
/// <c>fixture.wait</c> (<see cref="FixtureActions"/>), which the production list never has. A test builds its engine over it
/// with the internal <c>ScriptEngine.Create(ActionCatalogue)</c>. The source file is linked into each test project that
/// needs it.
/// </summary>
internal static class TestActions
{
    /// <summary>Makes the production list with more actions.</summary>
    /// <param name="actions">The actions to add, none named as one already listed.</param>
    /// <returns>The longer list.</returns>
    internal static ActionCatalogue With(params IEnumerable<ScriptAction> actions) => new(ActionCatalogue.Actions().Concat(actions));
}
