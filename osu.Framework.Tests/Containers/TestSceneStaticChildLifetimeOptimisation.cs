// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System.Collections.Generic;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Primitives;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Graphics.Rendering.Dummy;
using osu.Framework.Graphics.Rendering.Vertices;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Statistics;
using osu.Framework.Testing;
using osu.Framework.Tests.Visual;
using osuTK;
using osuTK.Graphics;

namespace osu.Framework.Tests.Containers
{
    [HeadlessTest]
    public partial class TestSceneStaticChildLifetimeOptimisation : FrameworkTestScene
    {
        [Test]
        public void TestStaticChildrenSkipRepeatedLifeChecksAndWakeOnExpire()
        {
            CountingContainer container = null!;
            Box child1 = null!;
            Box child2 = null!;

            AddStep("create container with unbounded children", () =>
            {
                Child = container = new CountingContainer
                {
                    Size = new Vector2(100),
                    Children = new Drawable[]
                    {
                        child1 = new Box { RelativeSizeAxes = Axes.Both },
                        child2 = new Box { RelativeSizeAxes = Axes.Both },
                    }
                };
            });

            AddUntilStep("children are alive", () => child1.IsAlive && child2.IsAlive);
            AddWaitStep("stabilise for a couple frames", 3);

            AddStep("reset scan counter", () => container.FullScans = 0);
            AddWaitStep("run idle frames", 5);
            AddAssert("no redundant child-life scans ran", () => container.FullScans == 0);

            AddStep("expire second child dynamically", () => child2.Expire());
            AddUntilStep("second child removed on expiry", () => !child2.IsAlive && container.Children.Count == 1);
            AddAssert("first child remains alive", () => child1.IsAlive);
        }

        [Test]
        public void TestCustomShouldBeAliveOverrideNeverFrozen()
        {
            ToggleAliveBox toggleChild = null!;
            Container host = null!;

            AddStep("create container with custom ShouldBeAlive child", () =>
            {
                Child = host = new Container
                {
                    Size = new Vector2(100),
                    Child = toggleChild = new ToggleAliveBox
                    {
                        RelativeSizeAxes = Axes.Both,
                        RemoveWhenNotAliveOverride = false,
                    }
                };
            });

            AddUntilStep("child initially alive", () => toggleChild.IsAlive);
            AddWaitStep("run frames", 4);

            AddStep("flip custom ShouldBeAlive off", () => toggleChild.AllowAlive = false);
            AddUntilStep("child becomes dead without LifetimeEnd change", () => !toggleChild.IsAlive && host.Children.Count == 1);

            AddStep("flip custom ShouldBeAlive back on", () => toggleChild.AllowAlive = true);
            AddUntilStep("child becomes alive again", () => toggleChild.IsAlive);
        }

        [Test]
        public void TestAnnularQuadRingAreaReduction()
        {
            var renderer = new DummyRenderer();
            using var texture = renderer.CreateTexture(128, 128);
            var vertices = new List<TexturedVertex2D>();

            long beforePixels = FrameStatistics.COUNTERS[(int)StatisticsCounterType.Pixels];
            var quad = new Quad(0, 0, 200, 200);
            renderer.DrawAnnularQuadRing(texture, quad, Color4.White, innerRadiusRatio: 0.78f, segments: 16, vertexAction: vertices.Add);

            long ringPixels = FrameStatistics.COUNTERS[(int)StatisticsCounterType.Pixels] - beforePixels;
            Assert.That(vertices.Count, Is.EqualTo(16 * 4));
            // Full 200x200 quad is 40,000 px; 16-segment r=0.78 ring with corner chamfers is ~48% (~19,170 px).
            Assert.That(ringPixels, Is.GreaterThan(15000).And.LessThan(24000));
        }

        private partial class CountingContainer : Container
        {
            public int FullScans;

            protected override bool CheckChildrenLife()
            {
                long before = FrameStatistics.COUNTERS[(int)StatisticsCounterType.CCL];
                bool changed = base.CheckChildrenLife();
                if (FrameStatistics.COUNTERS[(int)StatisticsCounterType.CCL] > before)
                    FullScans++;
                return changed;
            }
        }

        private partial class ToggleAliveBox : Box
        {
            public bool AllowAlive = true;
            public bool RemoveWhenNotAliveOverride;

            protected internal override bool ShouldBeAlive => AllowAlive;
            public override bool RemoveWhenNotAlive => RemoveWhenNotAliveOverride;
        }
    }
}
