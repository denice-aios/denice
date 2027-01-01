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
| `OwnershipFacts`, `OwnershipBody`, `FieldWrite` | The analysis read over a whole compilation: each body's points-to, the values written into each field (by any class), where each came from across calls, and the releases of each field. DN0110's native part, DN0113, DN0114 and DN0115 read it. |
| `NativeThings` | Which types are native values, which calls create one (the one creation decision) and which release one. |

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

## Departures from CA2000: a disposable returned as a task's result

A disposable an async method (or a task) returns as the task's result is owned by whoever takes the result out of the
task, exactly as if the method had returned it directly; the async method is never reported for returning it. Where the
result is taken out, and how CA2000 treats it (`DisposeOwnedObjectsAnalyzerTaskResultTests`):

| Taking the result out | CA2000 | DN0109 |
|---|---|---|
| `await task` | Same as DN0109: the awaited value is the task's result. | Same as CA2000 (no departure). |
| `task.Result` | The value is the property's own; disposing it does not dispose the result, so the creator call is reported ("not disposed") even when the receiver disposes it. | The value is the task's result: disposing it counts. |
| `task.GetAwaiter().GetResult()` | As `task.Result`: reported even when disposed. | The value is the task's result. |
| A call to a method taking `Task<T>` and returning `T` (an `Await<T>(Task<T>)` helper), followed or not | The call's value is the helper's own (CA2000 does not carry a caller's task results into the helper): reported even when disposed. | The call's value is the task's result. |

When the receiver does not dispose the object, DN0109 reports it at the receiver's call to the creator, where CA2000
reports it. Nothing else departs from CA2000: the task's result is used only where it is known (an async method or
`Task.FromResult` that was followed), as `await` already uses it.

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

## Native values (DN0109 and DN0110, beyond CA2000 and CA2213)

The same analysis tracks native values as it tracks disposable objects (`NativeOwnershipTests`); the equivalence tests
compare disposable types only, where nothing below applies.

- A native value is one raw native value (`nint`, `nuint`, a pointer, a function pointer, or a nullable `nint`/`nuint`)
  or a Denice `Handle` record. A `SafeHandle` is disposable and tracked as a disposable object.
- What creates one is decided in one place, `NativeThings.IsNativeCreation`: a P/Invoke only through what its declaration
  marks owned (its result with `[return: Owned]`, an `out` parameter with `[Owned]`); a call through a function pointer;
  .NET's native allocators (`Marshal.AllocHGlobal`, `NativeMemory.Alloc`, `NativeLibrary.Load` and their kin). An
  unmarked P/Invoke hands back a value its caller does not own.
- A call whose name says it ends one (close, free, release, destroy, delete, unref, unload, disconnect, terminate,
  unregister, dispose) releases the native values it is given or is made on. Recognition by name is a lower bound: a
  release named otherwise is not seen.
- A zero value (`0`, `IntPtr.Zero`, a null pointer) is null, so `if (h != 0) Close(h)` releases on every path. Pointer
  arithmetic keeps the value it started from; `Interlocked.Exchange` of a native value hands back the value it replaced.
- A Denice `Handle` record made from a native value is that value, and its `Value` is the record itself.
- DN0109 reports a native value a method makes and does not release, return, store or hand on, with its own message
  ("Release the native value made by '{0}'…", and a "not released on every path" form). An `[Owned]` native parameter
  must be released or passed on.
- DN0110 reports a native field a class owns (a native creation's value, followed through calls and into interface
  implementations, or an `[Owned]` parameter's, as `OwnershipFacts` reads it) when the class is not disposable, or its
  Dispose methods (the same ones CA2213 reads) never release it. These are reported at the compilation's end.

## DN0110 — dispose owned fields (CA2213 and CA1001)

DN0110 (`DisposeOwnedFieldsAnalyzer`, with `TypeFieldOwnership` and `FieldSource`) is a companion rule, not part of
DN0109: it judges a type across all its members (CA2213 and CA1001 are type-level rules reported at the type's end),
while DN0109 judges one method body. It shares DN0109's flow analysis, types and options. With no marks it reports
what CA2213 and CA1001 report (`DisposeOwnedFieldsAnalyzerEquivalenceTests`); CA2213 and CA1001 stay on.

Carried over from CA2213 (`DisposableFieldsShouldBeDisposed`):
- Only a disposable type with disposable fields (not a never-dispose type) is read; any invalid operation in the type
  stops all its reports.
- A field is owned when it has an initializer (whatever the value), or when a method with a disposable creation (or a
  constructor with a transfer-type parameter) assigns `this.field` an object the method created, or, in such a
  constructor, a parameter's object (points-to analysis, calls not followed by default).
- Each Dispose method (`Dispose`, `Dispose(bool)`, `DisposeAsync`, `DisposeCoreAsync`, `Close`) is analyzed with the
  type's disposable instance fields tracked from entry; a field counts as disposed when its object on entry ends
  disposed, maybe disposed, escaped or unknown. Calls are followed (CA2000's skip of methods without disposables does
  not apply here).
- Reported at the field, only when the type (or a base type, virtually) has a Dispose method.

Carried over from CA1001 (`TypesThatOwnDisposableFieldsShouldBeDisposable`):
- A type that is not disposable owns a disposable instance field assigned a `new` object (an assignment or an
  initializer); reported at the type, naming the fields in order.

Marks:
- A field assigned an `[Owned]` parameter's object (directly or through a local) is owned by its type, exactly as a
  created object is: a disposable type must dispose it in its Dispose method, and a type that is not disposable is
  reported. Both messages name the field and the parameter.
- A `[Borrowed]` parameter's object is never owned, even a transfer-type constructor parameter.
- A field from an unmarked parameter is unchanged.

Not carried over: the `excluded_symbol_names` and `excluded_type_names_with_derived_types` skip lists (as for DN0109),
and CA1001's skipping of generated code (DN0110 analyzes generated code, as CA2213 does).

## Not carried over

- `excluded_symbol_names`, `excluded_type_names_with_derived_types` (skip lists), `points_to_analysis_kind` and
  `copy_analysis`: options this repository does not set.
- `interprocedural_analysis_kind = ContextInsensitive`: treated as `None`.
