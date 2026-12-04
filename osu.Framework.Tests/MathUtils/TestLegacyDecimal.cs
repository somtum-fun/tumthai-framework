// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using NUnit.Framework;
using osu.Framework.Utils;

namespace osu.Framework.Tests.MathUtils
{
    /// <summary>
    /// Expected values are what <c>(decimal)value</c> gave on .NET 10 (checked against it over ~10 million values).
    /// </summary>
    [TestFixture]
    public class TestLegacyDecimal
    {
        [TestCase(5.2f, "5.2")]
        [TestCase(0.1f, "0.1")]
        [TestCase(-4.3f, "-4.3")]
        [TestCase(123456789f, "123456800")]
        [TestCase(1e-29f, "0")]
        [TestCase(0f, "0")]
        public void TestFromSingle(float value, string expected) => Assert.That(LegacyDecimal.FromSingle(value).ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected));

        [TestCase(5.2, "5.2")]
        [TestCase((double)5.2f, "5.19999980926514")]
        [TestCase(0.02800000086426735, "0.0280000008642674")]
        [TestCase(0.004000000189989805, "0.0040000001899898")]
        [TestCase(0.057999998331069946, "0.05799999833107")]
        [TestCase(-1234.5, "-1234.5")]
        public void TestFromDouble(double value, string expected) => Assert.That(LegacyDecimal.FromDouble(value).ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected));

        [Test]
        public void TestGeneric()
        {
            Assert.That(LegacyDecimal.From(1.4f), Is.EqualTo(1.4m));
            Assert.That(LegacyDecimal.From(180.3), Is.EqualTo(180.3m));
            Assert.That(LegacyDecimal.From(42), Is.EqualTo(42m));
        }

        [Test]
        public void TestOutOfRange()
        {
            Assert.Throws<OverflowException>(() => LegacyDecimal.FromDouble(1e30));
            Assert.Throws<OverflowException>(() => LegacyDecimal.FromSingle(float.NaN));
            Assert.Throws<OverflowException>(() => LegacyDecimal.FromDouble(double.PositiveInfinity));
        }
    }
}
