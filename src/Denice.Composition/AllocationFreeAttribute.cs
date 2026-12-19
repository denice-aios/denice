// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Marks a method, constructor or property whose code allocates no managed memory: DN0118 fails the build on any heap
/// allocation in it or in any method it calls, followed through this assembly's own code. A call it cannot follow (into
/// another assembly, through an interface or virtual member, or through a delegate) must reach a member that is itself
/// marked, or one on the analyzer's short list of library members that allocate nothing; every implementation or override
/// of a marked member must be marked too. Code that runs only on the way to or after a throw (a <c>throw</c>'s operand, a
/// <c>catch</c>'s filter and handler) is not counted: the throw itself allocates. It
/// lives in Denice.Composition, the assembly every other one references, so the lookup's own fast path can be marked.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class AllocationFreeAttribute : Attribute
{
}
