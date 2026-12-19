// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Composition;

/// <summary>
/// Marks a method, constructor or property that runs on every audio cycle or every drawn frame and must not allocate
/// managed memory each time it runs: DN0118 fails the build on any heap allocation in it or in any method it calls,
/// followed through this assembly's own code. Allocation that happens once, on first use, is allowed: a type's static
/// initialization, the runtime's storage for a thread's thread statics, a thread's first read of a thread-local or async
/// local. A call DN0118 cannot follow (into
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
