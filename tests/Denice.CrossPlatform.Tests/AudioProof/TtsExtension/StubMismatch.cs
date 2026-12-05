// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>Where the mix first differs from the plans' tone.</summary>
/// <param name="Utterance">The utterance's index in speak order.</param>
/// <param name="Frame">The plan frame the mixed sample was matched to.</param>
/// <param name="MixedIndex">The sample's index among the mix's non-zero samples.</param>
/// <param name="Expected">The plan's tone sample.</param>
/// <param name="Actual">The mixed sample.</param>
/// <param name="HostMilliseconds">When it was mixed, in host milliseconds.</param>
internal sealed record StubMismatch(int Utterance, int Frame, int MixedIndex, float Expected, float Actual, double HostMilliseconds);
