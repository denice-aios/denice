// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;

namespace Denice.Desktop.Startup;

/// <summary>The start's part of the desktop's registration, called from <see cref="Desktop.Registration.Register"/>.</summary>
internal static class Registration
{
    /// <summary>
    /// Registers the start: its steps, from which the plan is made (the status parts and the browser's warm-up audio), its
    /// one owner, and the transition to Online the timeline follows.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared(_ => new DesktopRunSession());
        foreach (string part in StatusStep.Parts)
        {
            IStatusEvidence source = part switch
            {
                IStatus.WebEngineGraphics => new GraphicsEvidence(),
                IStatus.WebEnginePage => new PageEvidence(),
                IStatus.WebServerApplication => new ServerEvidence(),
                _ => throw new InvalidOperationException($"No evidence source binds the status part '{part}'."),
            };
            r.Add<IStartupStep>(new StatusStep(part, source));
        }

        r.Add<IStartupStep>(new BrowserAudioStep());

        // The page's Web Audio lead is the one step the start may go online without, and only at its deadline: the permission
        // is this registration's, for the browser audio step, never the step's own.
        r.Add(new StartupCoordinator.DegradedPermission(typeof(BrowserAudioStep), [.. BrowserAudioStep.LossDescriptions]));
        r.Add<IStartupStep>(new MixerOutputStep());
        r.Shared<ILeadInPage>(_ => new PageLeadIn());
        r.Shared<StartupOwner>(_ => new StartupOwner());
        r.Shared<IStartupOnline>(_ => new StartupOnline());
    }
}
