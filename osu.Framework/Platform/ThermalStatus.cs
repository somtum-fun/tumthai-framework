// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

namespace osu.Framework.Platform
{
    /// <summary>
    /// Coarse device thermal state reported by the host OS (e.g. Android PowerManager thermal API).
    /// </summary>
    public enum ThermalStatus
    {
        None = 0,
        Light = 1,
        Moderate = 2,
        Severe = 3,
        Critical = 4,
    }
}
