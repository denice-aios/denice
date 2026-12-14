# DN0109 — dispose objects before losing scope

DN0109 replaces CA2000 (`DisposeObjectsBeforeLosingScope`, Microsoft.CodeAnalysis.NetAnalyzers 10.0.400, the version the
pinned SDK ships). It is CA2000's analysis rewritten on Roslyn's public flow-analysis API (`ControlFlowGraph`,
`IOperation`), so that ownership can be marked where the default is wrong. With no marks in the code it reports what
CA2000 reports; `DisposeOwnedObjectsAnalyzerEquivalenceTests` runs both over the same sources and compares the locations.

## How it is built

| Part | Role |
|------|------|
| `DisposeOwnedObjectsAnalyzer` | The rule: gates, runs the analysis per method body, reports. |
| `OwnershipAnalysis` (partial files) | One body's analysis. CA2000's two phases: a points-to phase, then a dispose phase that reads it. |
| `OwnershipFlowDriver` | The fixed-point walk over the graph (work list, finally and catch regions, exception-path pass). |
| `PointsTo`, `ObjectLocation`, `FlowEntity` | The objects a reference may point to, and the storage places that hold references. |
| `DisposeState` | Whether one object is disposed, with CA2000's merge table. |
| `DisposalTypes` | The types and methods the rule recognizes in a compilation. |
| `OwnershipReport` | Turns the exit states into diagnostics. |
| `OwnershipOptions` | The `.editorconfig` options. |

## CA2000 behaviours carried over

Each item names where CA2000 decides it (file in `src/Microsoft.CodeAnalysis.NetAnalyzers/…`) and is covered by an
equivalence test (`DisposeOwnedObjectsAnalyzerEquivalenceTests`).

### Which creations count
- Object creations (`new`, `new T()`, dynamic `new`) of a disposable type start "not disposed" (`HandleInstanceCreation`).
- A static method whose name starts with `Create` or `Open` (any case) makes a new disposable (FxCop compatibility,
  `IsDisposableCreationSpecialCase`).
- An `out` argument of a call that is not followed makes a new disposable at the argument; a `ref` argument becomes
  unknown (`ComputeAnalysisValueForEscapedRefOrOutArgument`).
- Disposable means: a reference type that is or implements `IDisposable` or `IAsyncDisposable`, `ConfiguredAsyncDisposable`,
  or a ref struct with a public instance `void Dispose()`.
- A method is analyzed only when its body has a disposable creation, invocation or `out` argument, or it is a
  constructor with a `Stream`, `TextReader`, `TextWriter` or `IResourceReader` parameter
  (`HasAnyDisposableCreationDescendant`); bodies with syntax errors or invalid operations are skipped
  (`SupportsFlowAnalysis`).
- Creations in a block reachable only past a branch a null check rules out are not tracked.

### Never-dispose types
- A type derived from `Task`, `StringReader`, and `MemoryStream` (that type only, not a type derived from it) never need
  disposing (`IsDisposableTypeNotRequiringToBeDisposed`).

### Disposing
- `Dispose()` (implementation, override, or `IDisposable.Dispose`), `Dispose(bool)`, `DisposeAsync()` dispose the
  instance; `Close()` does too unless called on `this` (`GetDisposeMethodKind`, `VisitInvocation_NonLambdaOrDelegateOrLocalFunction`).
  `DisposeAsyncCore`/`DisposeCoreAsync` and `CloseAsync` do not.
- `using`, `using var`, `await using` and `foreach` dispose through the `Dispose` calls Roslyn's control flow graph
  lowers them to.
- A null check (`x == null`, `x != null`, `x is null` as lowered, `x?.`) marks the checked object "invalid" on the branch
  where it is null, so disposing on the other branch counts as disposed.
- An object disposed only inside catch regions it was not created in counts as not disposed (`ComputeDiagnostics`).

### Escapes (the object leaves the method and is not reported)
- Returned from the analyzed method (also wrapped in the task of an `async` method, and through `Task.FromResult`).
- Assigned to a field, property or array element (also through `??=`, `Interlocked.Exchange` and
  `Interlocked.CompareExchange`), or put in an array initializer (FxCop compatibility).
- Passed to an `Add`, `AddOrUpdate`, `GetOrAdd`, `TryAdd`, `TryUpdate` or `Add…` method of a type implementing
  `ICollection`, `ICollection<T>` or `IReadOnlyCollection<T>`.
- Converted by a user-defined conversion.
- Passed by `ref` to a call that is not followed; stored in a `ref` or `out` parameter of the analyzed method.
- Contents of a returned or stored tuple or struct escape with it.

### Ownership transfer at a call that is not followed (`IsDisposeOwnershipTransfer`)
- `dispose_ownership_transfer_at_constructor` (default `false`): any argument to a constructor transfers.
- `dispose_ownership_transfer_at_method_call` (default `false`): any argument to a method transfers.
- With the defaults: an argument to a `Stream`, `TextReader`, `TextWriter` or `IResourceReader` parameter of a
  constructor, or of a static `Create…`/`Open…` method, transfers.
- An argument to an `out` parameter never transfers: the caller owns what comes back.
- A parameter of one of those four types in a constructor (or any constructor parameter with
  `dispose_ownership_transfer_at_constructor`) is owned by the method on entry (`SetValueForParameterPointsToLocationOnEntry`).
  CA2000 never reports a parameter itself, only objects the method creates.

### Try pattern
- An `out` argument of a `bool` method is not a valid object on the branch where the call returned `false`.
- The last `out` argument of a `bool TryGet…` method is never tracked.

### Exception paths (`dispose_analysis_kind`, default `NonExceptionPaths`)
- `NonExceptionPaths`: only paths without exceptions are checked; `AllPaths` also checks the state at the exit after an
  exception-path pass and at exceptions the method lets out; the `…OnlyNotDisposed` kinds report only "not disposed".
- A `throw` keeps the state for the catch that handles it and for the finally regions it passes through; on the
  exception-path pass, every call that is not followed and every member access on a reference that may be null adds the
  state there as a `System.Exception`.
- A catch region starts from the merged states at the start of its try region and at every branch out of it.
- When a method has a try region, CA2000's points-to phase runs the exception-path pass too, and the dispose phase reads
  the objects it found; so an object a finally region disposes through a variable assigned on another path counts.
- For an exception a followed call lets out, the caller keeps its own state at the call (CA2000 clones the current state
  there), so an object made inside the call is never reported at the call along that exception.

### Interprocedural analysis (`InterproceduralAnalysisConfiguration`, `PerformInterproceduralAnalysis`)
- Calls to non-virtual, non-abstract, non-override methods and constructors with a body in this compilation are followed
  with their arguments (context-sensitive); lambdas and local functions too, including through a delegate whose target is
  known.
- At most 3 method calls and 3 lambda or local function calls deep (`max_interprocedural_method_call_chain`,
  `max_interprocedural_lambda_or_local_function_call_chain`); `interprocedural_analysis_kind = None` follows only lambdas
  and local functions.
- On non-exception paths, a method that neither takes nor returns `object`, a delegate or something disposable is not
  followed (`SkipInterproceduralAnalysis`).
- A followed body that disposes, stores or returns its argument decides what happens to the caller's object; an object
  it makes and returns is reported at the call in the caller, an object it makes and keeps is reported in it alone.
- Lambdas that are never invoked in the method are not followed, so creations inside them are not reported.

### Points-to details CA2000 relies on
- Fields and properties of reference-type instances are not tracked (partial points-to analysis); variables, flow
  captures and members of value types (tuples, structs) are.
- Null-state inference from casts, `as`, `is` patterns and null checks decides which branches can be taken.
- Up to 20 possible objects per reference; more become unknown.

### Messages
- "Call System.IDisposable.Dispose on object created by '{0}' before all references to it are out of scope" (not
  disposed), and the "may be disposed" message recommending the dispose pattern, each also in its exception-path form.
  A location is reported once; "not disposed" wins over "may be disposed".

## Marks (`Denice.Abstractions.Ownership`)

With no marks present DN0109 equals CA2000. Marks change only the spot they are on
(`DisposeOwnedObjectsAnalyzerMarkTests`):

- An argument passed to an `[Owned]` parameter leaves the caller: no report at the caller for that object, also when the
  callee has a body here and is followed (the mark wins over what the body does).
- An argument passed to a `[Borrowed]` parameter stays with the caller: no transfer (also not for a `Stream`, `TextReader`,
  `TextWriter` or `IResourceReader` constructor parameter), and a followed callee's dispose or store of it does not count
  for the caller.
- A parameter marked `[Owned]`: the method owns the object on entry. It must dispose it on every path, or pass it on:
  as an argument to an `[Owned]` parameter, returned, or carried out as CA2000's escape rules carry a created object
  (stored in a field, property or array, added to a collection, handed to a transfer-type constructor parameter).
  Otherwise it is reported at the parameter ("not disposed" also when disposed on some paths only).
- A parameter marked `[Borrowed]`: the method does not own it. Disposing it (`Dispose`, `using`, a followed call that
  disposes it) or passing it to an `[Owned]` parameter is reported where that happens (at the call, for a followed call).
- A mark on an `out` parameter is not read: what comes back through `out` is always the caller's.

## Not carried over

- `excluded_symbol_names`, `excluded_type_names_with_derived_types` (skip lists), `points_to_analysis_kind` and
  `copy_analysis`: options this repository does not set.
- `interprocedural_analysis_kind = ContextInsensitive`: treated as `None`.
