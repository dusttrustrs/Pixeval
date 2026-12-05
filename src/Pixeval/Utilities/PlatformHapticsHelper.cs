// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;

namespace Pixeval.Utilities;

/// <summary>
/// Provides lightweight platform haptic feedback callbacks for tactile mobile gestures.
/// </summary>
public static class PlatformHapticsHelper
{
    public static Action? LightImpact { get; set; }

    public static Action? SelectionChanged { get; set; }
}
