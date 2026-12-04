// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Numerics;

namespace osu.Framework.Utils
{
    /// <summary>
    /// <see cref="float"/> and <see cref="double"/> to <see cref="decimal"/> the way .NET 10 and older convert them.
    /// </summary>
    /// <remarks>
    /// .NET 11 converts exactly (<c>(decimal)5.2f</c> is <c>5.19999980926513671875</c>), where older .NET rounded to the
    /// type's significant digits (7 for <see cref="float"/>, 15 for <see cref="double"/>: <c>5.2</c>). Code that rounds on
    /// <see cref="decimal"/> to get "real" base-10 values, or that has to match results worked out on older .NET (legacy
    /// scoring), uses this instead of a cast.
    /// Ported from .NET 10's <c>Decimal.DecCalc.VarDecFromR4</c> / <c>VarDecFromR8</c> (dotnet/runtime, MIT licence).
    /// </remarks>
    public static class LegacyDecimal
    {
        private const int max_scale = 28;

        private static ReadOnlySpan<double> doublePowers10 =>
        [
            1, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9,
            1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19,
            1e20, 1e21, 1e22, 1e23, 1e24, 1e25, 1e26, 1e27, 1e28, 1e29,
            1e30, 1e31, 1e32, 1e33, 1e34, 1e35, 1e36, 1e37, 1e38, 1e39,
            1e40, 1e41, 1e42, 1e43, 1e44, 1e45, 1e46, 1e47, 1e48, 1e49,
            1e50, 1e51, 1e52, 1e53, 1e54, 1e55, 1e56, 1e57, 1e58, 1e59,
            1e60, 1e61, 1e62, 1e63, 1e64, 1e65, 1e66, 1e67, 1e68, 1e69,
            1e70, 1e71, 1e72, 1e73, 1e74, 1e75, 1e76, 1e77, 1e78, 1e79,
            1e80
        ];

        /// <summary>
        /// Any number to <see cref="decimal"/>: <see cref="float"/> and <see cref="double"/> like .NET 10
        /// (<see cref="FromSingle"/>, <see cref="FromDouble"/>), everything else as <see cref="decimal.CreateTruncating{TOther}"/>.
        /// </summary>
        public static decimal From<T>(T value)
            where T : INumberBase<T>
        {
            if (typeof(T) == typeof(float))
                return FromSingle(float.CreateTruncating(value));
            if (typeof(T) == typeof(double))
                return FromDouble(double.CreateTruncating(value));

            return decimal.CreateTruncating(value);
        }

        /// <summary>
        /// <paramref name="value"/> rounded to 7 significant digits, as <c>(decimal)value</c> gave on .NET 10.
        /// </summary>
        /// <exception cref="OverflowException">The value is outside <see cref="decimal"/>'s range, or not a number.</exception>
        public static decimal FromSingle(float value)
        {
            int exp = (int)((BitConverter.SingleToUInt32Bits(value) >> 23) & 0xFF) - 126;
            if (exp < -94)
                return 0;

            if (exp > 96)
                throw new OverflowException("Value was either too large or too small for a Decimal.");

            bool negative = value < 0;
            double dbl = Math.Abs(value);

            int power = 6 - ((exp * 19728) >> 16);
            scale(ref dbl, ref power, 1e7, 1e6);

            ulong mantissa = (ulong)(long)Math.Round(dbl);
            return build(mantissa, power, negative, 6);
        }

        /// <summary>
        /// <paramref name="value"/> rounded to 15 significant digits, as <c>(decimal)value</c> gave on .NET 10.
        /// </summary>
        /// <exception cref="OverflowException">The value is outside <see cref="decimal"/>'s range, or not a number.</exception>
        public static decimal FromDouble(double value)
        {
            int exp = (int)((BitConverter.DoubleToUInt64Bits(value) >> 52) & 0x7FF) - 1022;
            if (exp < -94)
                return 0;

            if (exp > 96)
                throw new OverflowException("Value was either too large or too small for a Decimal.");

            bool negative = value < 0;
            double dbl = Math.Abs(value);

            int power = 14 - ((exp * 19728) >> 16);
            scale(ref dbl, ref power, 1e15, 1e14);

            ulong mantissa = (ulong)(long)Math.Round(dbl);
            return build(mantissa, power, negative, 14);
        }

        /// <summary>
        /// Scales <paramref name="dbl"/> by 10^<paramref name="power"/> so it holds the number's significant digits
        /// as an integer part in [<paramref name="lowerBound"/>, <paramref name="upperBound"/>).
        /// </summary>
        private static void scale(ref double dbl, ref int power, double upperBound, double lowerBound)
        {
            if (power >= 0)
            {
                if (power > max_scale)
                    power = max_scale;

                dbl *= doublePowers10[power];
            }
            else
            {
                if (power != -1 || dbl >= upperBound)
                    dbl /= doublePowers10[-power];
                else
                    power = 0;
            }

            if (dbl < lowerBound && power < max_scale)
            {
                dbl *= 10;
                power++;
            }
        }

        private static decimal build(ulong mantissa, int power, bool negative, int maxTrailingZeros)
        {
            if (mantissa == 0)
                return 0;

            if (power < 0)
            {
                // A whole number past the significant digits: mantissa * 10^-power.
                decimal whole = mantissa;
                for (int i = 0; i < -power; i++)
                    whole *= 10;

                return negative ? -whole : whole;
            }

            // Drop trailing zeros the scale allows, like .NET 10 did (this only changes the scale, not the value).
            int removable = Math.Min(power, maxTrailingZeros);

            while (removable > 0 && mantissa % 10 == 0)
            {
                mantissa /= 10;
                power--;
                removable--;
            }

            return new decimal((int)(uint)mantissa, (int)(uint)(mantissa >> 32), 0, negative, (byte)power);
        }
    }
}
