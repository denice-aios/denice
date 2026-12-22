// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The graphics process a crash of Chromium's graphics targets: the live process that announced itself, and how many
/// graphics processes had ended before it (<see cref="GraphicsProcessReporter.Target"/>); the next end is this process's.
/// </summary>
/// <param name="Process">The process's id.</param>
/// <param name="Losses">The ends reported before it (<see cref="GraphicsProcessReporter.Losses"/>).</param>
internal sealed record GraphicsTarget(int Process, int Losses);
