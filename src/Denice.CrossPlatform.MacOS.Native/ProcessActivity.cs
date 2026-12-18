// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IProcessActivity"/> adapter: the single owner of Foundation's <c>NSProcessInfo</c> activity, whose
/// token it keeps retained for as long as the activity lasts. Objective-C messages go through
/// <see cref="IObjectiveCRuntime"/>. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface.
/// </summary>
internal sealed class ProcessActivity : IProcessActivity, IDisposable
{
    // NSProcessInfo.h: NSActivityLatencyCritical (0xFF00000000) and NSActivityUserInitiated (0x00FFFFFF, idle system sleep
    // disabled included).
    private const long LatencyCriticalUserInitiated = 0xFF00000000L | 0x00FFFFFFL;

    private RetainedObject? _activity;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessActivity"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal ProcessActivity()
    {
    }

    /// <inheritdoc />
    public bool BeginLatencyCritical(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (_activity is not null)
        {
            return true;
        }

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            nint processInfo = runtime.Call(runtime.Class("NSProcessInfo"), "processInfo");
            long options = LatencyCriticalUserInitiated;
            nint activity = runtime.Send(processInfo, runtime.Selector("beginActivityWithOptions:reason:"), (nint)options, runtime.NewString(reason));
            if (activity == 0)
            {
                return false;
            }

            // The activity comes autoreleased; it lasts while it is kept, so it is retained until it ends.
            _activity = runtime.Own(runtime.Call(activity, "retain"));
            return true;
        }
        finally
        {
            runtime.Release(pool);
        }
    }

    /// <inheritdoc />
    public void Finish() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_activity is { } activity)
        {
            IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
            nint processInfo = runtime.Call(runtime.Class("NSProcessInfo"), "processInfo");
            _ = runtime.Send(processInfo, runtime.Selector("endActivity:"), activity, 0);
        }

        _activity?.Dispose();
        _activity = null;
    }
}
