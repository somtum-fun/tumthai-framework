// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Runtime.InteropServices;
using osuTK;
using osuTK.Graphics;

namespace osu.Framework.Graphics.Rendering
{
    /// <summary>
    /// Screen-space geometry and flat sRGB colour of a single textured quad for bulk submission via <see cref="IRenderer.DrawTexturedQuads"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct TexturedQuad2D
    {
        public readonly Vector2 TopLeft;
        public readonly Vector2 TopRight;
        public readonly Vector2 BottomRight;
        public readonly Vector2 BottomLeft;
        public readonly Color4 Colour;

        public TexturedQuad2D(Vector2 topLeft, Vector2 topRight, Vector2 bottomRight, Vector2 bottomLeft, Color4 colour)
        {
            TopLeft = topLeft;
            TopRight = topRight;
            BottomRight = bottomRight;
            BottomLeft = bottomLeft;
            Colour = colour;
        }
    }
}
