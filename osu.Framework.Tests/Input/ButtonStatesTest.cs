// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using NUnit.Framework;
using osu.Framework.Input.States;

namespace osu.Framework.Tests.Input
{
    [TestFixture]
    public class ButtonStatesTest
    {
        [Test]
        public void TestHeldButtonsReuseEmptyArrays()
        {
            var before = new ButtonStates<int> { 1, 2 };
            var after = new ButtonStates<int> { 2, 1 };
            var difference = after.EnumerateDifference(before);
            Assert.That(difference.Pressed, Is.SameAs(Array.Empty<int>()));
            Assert.That(difference.Released, Is.SameAs(Array.Empty<int>()));
        }

        [Test]
        public void TestPartialChanges()
        {
            var before = new ButtonStates<int> { 1, 2 };
            var after = new ButtonStates<int> { 2, 3 };
            var difference = after.EnumerateDifference(before);
            Assert.That(difference.Pressed, Is.EqualTo(new[] { 3 }));
            Assert.That(difference.Released, Is.EqualTo(new[] { 1 }));

            after.Add(1);
            difference = after.EnumerateDifference(before);
            Assert.That(difference.Pressed, Is.EqualTo(new[] { 3 }));
            Assert.That(difference.Released, Is.Empty);
        }
    }
}
