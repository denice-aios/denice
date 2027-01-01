// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>The graphics process the page was seen drawing from, with its frames flowing, and when (<see cref="GraphicsProcessReporter.Drawing"/>).</summary>
/// <param name="Target">The process and how many losses came before it.</param>
/// <param name="At">When its frames had flowed long enough, the clock's timestamp.</param>
internal sealed record GraphicsDrawing(GraphicsTarget Target, long At);
