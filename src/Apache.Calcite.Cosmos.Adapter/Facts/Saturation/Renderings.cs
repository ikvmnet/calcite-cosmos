using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

using Apache.Calcite.Cosmos.Facts.Rendering;

using Eggnog;

using static Apache.Calcite.Cosmos.Facts.Saturation.JsonValues;

namespace Apache.Calcite.Cosmos.Facts.Saturation
{

    /// <summary>
    /// What a stored scalar renders as through <c>JSON_VALUE</c>, read backwards: which values a text could have come
    /// from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A number renders as Java spells it</b>, which parses back to the number: <c>30</c>, <c>30.0</c>,
    /// <c>1.0E30</c>, and from a <c>BigDecimal</c> <c>1E+30</c>. So only text in that grammar can be a number's
    /// rendering — in some spellings and not others.
    /// </para>
    /// <para>
    /// <b>And as the service holds it</b>: an int64 as itself, any other number as its double
    /// (<c>Service.NumbersBeyondLongCompareAsDoubles</c>), returned as its digits where it is whole within a long, as every
    /// integer a long holds is however it was written (<c>Service.IntegralNumbersReadBackAsHeld</c>): 30.0 renders as
    /// <c>30</c>, 0.10000000000000001 as <c>0.1</c>, and 6.0000000000000001 as <c>6</c> on the emulator, Azure's spelling
    /// of that one unmeasured. So a number may render as every text whose double its double is, and as no other.
    /// </para>
    /// <para>
    /// <b>A domain names the number only where a decimal holds the text exactly</b>, at most 28 significant digits. Text
    /// longer than that is still a number's rendering, and stands for a number of either kind, not for a value.
    /// </para>
    /// </remarks>
    internal static class Renderings
    {

        /// <summary>
        /// The magnitude from which a double's unit in the last place is whole: 2^52.
        /// </summary>
        /// <remarks>
        /// A cast to <c>DOUBLE</c> rounds a stored integer and the literal it is compared with by up to half of that unit
        /// each, so from here two whole numbers a unit apart may compare equal — measured, <c>= 2^60</c> keeps a stored
        /// 2^60 + 1 — and no window a unit wide holds around a bound. The parses read where they round from as their rows
        /// state it (<c>RoundsFrom</c>); this is the magnitude <see cref="PointedSide"/> and a cell's pointed side read,
        /// held equal to those rows by the registry's test.
        /// </remarks>
        public const long DoubleUnitFrom = 1L << 52;

        /// <summary>Whether a unit may be in a stored number's rendering: a digit, a point, an exponent's letter, a sign (<see cref="MayBeNumberText"/>).</summary>
        public static bool MayBeNumberUnit(char unit) => unit is (>= '0' and <= '9') or '.' or 'e' or 'E' or '+' or '-';

        /// <summary>
        /// Determines whether text is in the grammar a stored number renders in: digits, a point, an exponent, a sign.
        /// </summary>
        public static bool MayBeNumberText(string text)
        {
            var i = 0;
            if (i < text.Length && text[i] is '+' or '-')
                i++;

            var digits = 0;
            while (i < text.Length && text[i] is >= '0' and <= '9')
            {
                i++;
                digits++;
            }

            if (i < text.Length && text[i] == '.')
            {
                i++;
                while (i < text.Length && text[i] is >= '0' and <= '9')
                {
                    i++;
                    digits++;
                }
            }

            if (digits == 0)
                return false;

            if (i < text.Length && text[i] is 'e' or 'E')
            {
                i++;
                if (i < text.Length && text[i] is '+' or '-')
                    i++;

                var exponent = 0;
                while (i < text.Length && text[i] is >= '0' and <= '9')
                {
                    i++;
                    exponent++;
                }

                if (exponent == 0)
                    return false;
            }

            return i == text.Length;
        }

        /// <summary>
        /// Reads number text as the decimal it spells, where a decimal holds it exactly: never .NET's parse, which reads
        /// <c>1E-50</c> as 0 and a text past 28 places rounded.
        /// </summary>
        public static bool TryExactNumber(string text, out decimal value)
        {
            value = 0;
            return MayBeNumberText(text) && SignificantDigits(text) <= 28 && ExactDecimal(text) is var (digits, exponent) && TryDecimal(digits, exponent, out value);
        }

        /// <summary>The text Calcite renders a boolean as.</summary>
        public static string BooleanText(string value) => value == Of(true) ? "true" : "false";

        /// <summary>
        /// Determines whether a stored number may render as the text: whether the text is a number's rendering whose double
        /// is this one's, which an equal value's is.
        /// </summary>
        public static bool MayRenderAs(string value, string text) =>
            MayBeNumberText(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && DoubleBound.Of(value) == parsed;

        /// <summary>
        /// Determines whether some number of the kind within the bounds may render as the text: one whose double is the
        /// text's.
        /// </summary>
        public static bool MayRenderWithin(string text, bool integral, Bound? lower, Bound? upper) =>
            MayBeNumberText(text) && (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) == false || MayHoldDouble(d, integral, lower, upper));

        /// <summary>
        /// Determines whether some number of the kind within the bounds has the double: its rounding interval
        /// (<see cref="DoubleBound.Rounding"/>) meets the bounds, at an integer where the kind is integral.
        /// </summary>
        public static bool MayHoldDouble(double d, bool integral, Bound? lower, Bound? upper)
        {
            if (double.IsNaN(d))
                return false;

            var (low, high) = DoubleBound.Rounding(d);
            var l = low is decimal a ? lower is Bound x ? Bound.StricterLower(x, Bound.AtLeast(a)) : Bound.AtLeast(a) : lower;
            var u = high is decimal b ? upper is Bound y ? Bound.StricterUpper(y, Bound.AtMost(b)) : Bound.AtMost(b) : upper;
            if (l is not Bound least || u is not Bound most)
                return true;

            return (integral ? Bound.NoIntegerBetween(least, most) : Bound.NoNumberBetween(least, most)) == false;
        }

        /// <summary>
        /// Determines whether a structure may render as the text: an array as <c>[…]</c>, an object as <c>{…}</c>.
        /// </summary>
        public static bool MayRenderStructure(string type, string text) =>
            type == ArrayType ? text.StartsWith('[') : type == ObjectType && text.StartsWith('{');

        /// <summary>
        /// Determines whether a structure's rendering, <c>[…]</c> or <c>{…}</c>, may match a pattern as read (G7): its
        /// first unit, where read as itself, the opening bracket and its last the closing one, and two units at least where
        /// none is a run.
        /// </summary>
        public static bool MayRenderStructureLike(string type, LikePattern pattern)
        {
            if (type is not (ArrayType or ObjectType) || pattern.Units.Count == 0)
                return false;

            var (open, close) = type == ArrayType ? ("[", "]") : ("{", "}");
            bool May(int i, string bracket) => pattern.Units[i].Row.Reads != LikeUnit.Itself || pattern.Units[i].Unit == bracket;
            return May(0, open) && May(pattern.Units.Count - 1, close) && (pattern.Units.Count >= 2 || pattern.Units[0].Row.Reads == LikeUnit.Run);
        }

        /// <summary>Determines whether two scalars may be one value: numbers by their value, anything else by its spelling.</summary>
        public static bool SameValue(string a, string b) => IsNumber(a) && IsNumber(b) ? SameNumber(a, b) : a == b;

        /// <summary>
        /// Determines whether two numbers may be one value as the service holds them: of one double, which two equal
        /// values are (<c>Service.NumbersBeyondLongCompareAsDoubles</c>).
        /// </summary>
        public static bool SameNumber(string a, string b) => DoubleBound.Of(a) == DoubleBound.Of(b);

        /// <summary>Determines whether a number of the kind within bounds may be the value as the service holds it: of its double.</summary>
        public static bool NumberWithin(string value, bool integral, Bound? lower, Bound? upper) => MayHoldDouble(DoubleBound.Of(value), integral, lower, upper);

        /// <summary>
        /// The number as Azure returns it, where a decimal holds that: an integer within a long as itself, and any other
        /// number as its double's shortest digits (<c>Service.NumbersBeyondLongCompareAsDoubles</c> holds it so,
        /// <c>Service.IntegralNumbersReadBackAsHeld</c> returns it so), 0.10000000000000001 as 0.1; <c>null</c> where no
        /// decimal holds them. The emulator holds an integer written with a point as its double (<see cref="PointedSide"/>).
        /// </summary>
        public static decimal? AsServed(string value)
        {
            if (TryNumberOf(value, out var x) && TypeOf(value) == IntegerType && x >= long.MinValue && x <= long.MaxValue)
                return x;

            var d = DoubleBound.Of(value);
            return double.IsFinite(d) && TryExactNumber(d.ToString("R", CultureInfo.InvariantCulture), out var shortest) ? shortest : null;
        }

        /// <summary>2^63, the least double past a long.</summary>
        public const double LongCeiling = 9.2233720368547758E18;

        /// <summary>1e20, from which a whole double was measured coming back with an exponent (<c>Service.IntegralNumbersReadBackAsHeld</c>).</summary>
        public const double DigitsBelow = 1e20;

        /// <summary>
        /// Whether both targets return the number as digits (<c>Service.IntegralNumbersReadBackAsHeld</c>): an integer a long
        /// holds, however written, since Azure holds one written with a point as an int64 and the emulator as its double, whose
        /// digits it returns, so one whose double is below 2^63 too; 30.0 and 3e1 come back <c>30</c>.
        /// </summary>
        public static bool ServedAsDigits(string value) =>
            TypeOf(value) == IntegerType && TryNumberOf(value, out var x) && x >= long.MinValue && x <= long.MaxValue && DoubleBound.Of(x) is var d && d >= -LongCeiling && d < LongCeiling;

        /// <summary>
        /// Whether the service may return a number as digits: an integer, and a fraction whose double is whole below 1e20, which
        /// the emulator returns as that double's digits, as it does a whole number it holds as a double, and Azure was not
        /// measured returning.
        /// </summary>
        public static bool MayServeAsDigits(string value) =>
            TypeOf(value) == IntegerType || TypeOf(value) == FractionType && DoubleBound.Of(value) is var d && Math.Floor(d) == d && Math.Abs(d) < DigitsBelow;

        /// <summary>
        /// The side of a literal an integer lies on as the emulator may return it, which holds one written with a point as its
        /// double from 2^53 on (<c>Service.IntegralNumbersReadBackAsHeld</c>, 9007199254740993.0 as 9007199254740992): the
        /// double's side of the literal's, <c>null</c> where the two are one double, since digits whose double that is lie on
        /// either side; none for a number no double moves.
        /// </summary>
        public static int?[] PointedSide(string value, decimal c) =>
            TypeOf(value) == IntegerType && TryNumberOf(value, out var x) && Math.Abs(x) >= DoubleUnitFrom
                ? [DoubleBound.Of(x).CompareTo(DoubleBound.Of(c)) is var side && side != 0 ? Math.Sign(side) : null] : [];

        /// <summary>
        /// Whether a decimal is its double's shortest digits, as every bound or literal written short enough is: then a number
        /// above it is above it as the service returns it too, since its double's shortest digits lie above the midpoint below
        /// that double.
        /// </summary>
        public static bool IsShortestDouble(decimal x) =>
            TryExactNumber(DoubleBound.Of(x).ToString("R", CultureInfo.InvariantCulture), out var shortest) && shortest == x;

        /// <summary>
        /// The least a number at or above a bound may be as written or as the service returns it: the bound, where it is its
        /// double's shortest digits (<see cref="IsShortestDouble"/>), and the least of that double's rounding interval
        /// otherwise; <c>null</c> where no decimal holds that.
        /// </summary>
        public static decimal? ServedFloor(decimal x) => IsShortestDouble(x) ? x : DoubleBound.Rounding(DoubleBound.Of(x)).Low;

        /// <summary>The most a number at or below a bound may be as written or as the service returns it (<see cref="ServedFloor"/>).</summary>
        public static decimal? ServedCeiling(decimal x) => IsShortestDouble(x) ? x : DoubleBound.Rounding(DoubleBound.Of(x)).High;

        /// <summary>A number's value as a double, exact or approximate.</summary>
        public static double DoubleOf(string value) =>
            TryNumberOf(value, out var exact) ? (double)exact : ApproximateOf(value) ?? double.NaN;

        // A cast of text to a number, as Calcite converts one: the text trimmed as Java's String.trim trims, every character
        // up to U+0020 off either end, then parsed by Java, which raises on what it cannot parse
        // (CalciteJsonValueMeasurementTests); null is the raise. The grammars are compiled on first use, so that planning,
        // which reads this class, builds none.
        static string Trimmed(string text) => text.Trim(JavaTrims);

        /// <summary>What Java's <c>String.trim</c> takes off either end: every character up to U+0020.</summary>
        internal static readonly char[] JavaTrims = [.. Enumerable.Range(0, ' ' + 1).Select(c => (char)c)];

        /// <summary>
        /// Whether Calcite's cast of text to <c>BIGINT</c> reads it as a timestamp rather than parsing it: text that starts
        /// <c>199</c>, untrimmed, and holds a colon (<c>SqlFunctions.toLong</c>), whose value hangs on the local time zone.
        /// </summary>
        public static bool ReadsAsTimestamp(string text) => text.StartsWith("199", StringComparison.Ordinal) && text.Contains(':');

        /// <summary>Java's integer parse, for <c>INTEGER</c> and <c>BIGINT</c>: a whole number within the type, or <c>null</c>.</summary>
        public static decimal? ParseInteger(string text, decimal least, decimal most) =>
            Regex.IsMatch(Trimmed(text), @"^[+-]?[0-9]+$", RegexOptions.CultureInvariant)
            && decimal.TryParse(Trimmed(text), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) && whole >= least && whole <= most ? whole : null;

        /// <summary>The double parse of <c>DOUBLE</c>, correctly rounded, which takes no type suffix; or <c>null</c>.</summary>
        public static double? ParseDouble(string text) =>
            Regex.IsMatch(Trimmed(text), @"^[+-]?(NaN|Infinity|(([0-9]+\.?[0-9]*|\.[0-9]+)([eE][+-]?[0-9]+)?))$", RegexOptions.CultureInvariant)
            && double.TryParse(Trimmed(text), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

        /// <summary>
        /// <c>BigDecimal</c>'s parse, for <c>RETURNING DECIMAL</c>: the number in <see cref="JsonValues"/>' spelling, exact
        /// where a decimal holds the text's value and held approximately past one; or <c>null</c>, where Java raises.
        /// </summary>
        /// <remarks>
        /// Never .NET's decimal parse, which reads <c>1e-50</c> as 0 and rounds a text past 28 places, each an exact spelling
        /// of another number. Only the test model's reading of a cell reads it; production compares through
        /// <see cref="DecimalSide"/>, exact at any length.
        /// </remarks>
        public static string? ParseDecimal(string text) => ExactDecimal(text) is not { } x ? null
            : TryDecimal(x.Digits, x.Exponent, out var exact) ? Of(exact)
            : Approximately(double.Parse(Trimmed(text), NumberStyles.Float, CultureInfo.InvariantCulture), x.Exponent >= 0);

        /// <summary>
        /// The sign of the number <c>BigDecimal</c> parses text as, less a decimal, exactly; or <c>null</c>, where Java raises.
        /// </summary>
        public static int? DecimalSide(string text, decimal c)
        {
            if (ExactDecimal(text) is not var (digits, exponent))
                return null;

            // c = u / 10^s. Of one sign, the magnitudes' orders of ten decide, unless they are within one, where the two are
            // scaled to the lesser power, a few digits more than the two hold.
            var parts = decimal.GetBits(c);
            var (u, s) = (new BigInteger((uint)parts[2]) << 64 | new BigInteger((uint)parts[1]) << 32 | (uint)parts[0], (parts[3] >> 16) & 0xFF);
            var sign = c == 0 ? 0 : c < 0 ? -1 : 1;
            if (digits.Sign != sign || digits.IsZero)
                return digits.Sign.CompareTo(sign);

            var (x, n) = (BigInteger.Abs(digits), (long)BigInteger.Abs(digits).ToString(CultureInfo.InvariantCulture).Length);
            var m = (long)u.ToString(CultureInfo.InvariantCulture).Length;
            var magnitude = n - 1 + exponent >= m - s ? 1 : m - 1 - s >= n + exponent ? -1
                : (x * BigInteger.Pow(10, (int)(exponent - Math.Min(exponent, -s)))).CompareTo(u * BigInteger.Pow(10, (int)(-s - Math.Min(exponent, -s))));
            return magnitude * sign;
        }

        /// <summary>
        /// Text in <c>BigDecimal</c>'s grammar as its digits and a power of ten, trailing zeros taken out; <c>null</c> where
        /// Java raises, an exponent or a scale past an <c>int</c> among it.
        /// </summary>
        static (BigInteger Digits, long Exponent)? ExactDecimal(string text)
        {
            var match = Regex.Match(Trimmed(text), @"^(?<sign>[+-]?)(?:(?<whole>[0-9]+)\.?(?<fraction>[0-9]*)|\.(?<fraction>[0-9]+))(?:[eE](?<exponent>[+-]?[0-9]+))?$", RegexOptions.CultureInvariant);
            if (match.Success == false)
                return null;

            var (whole, fraction, exponent) = (match.Groups["whole"].Value, match.Groups["fraction"].Value, 0L);
            if (match.Groups["exponent"].Success && long.TryParse(match.Groups["exponent"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) == false
                || exponent is < int.MinValue or > int.MaxValue || fraction.Length - exponent is < int.MinValue or > int.MaxValue)
                return null;

            var digits = BigInteger.Parse("0" + whole + fraction, CultureInfo.InvariantCulture) * (match.Groups["sign"].Value == "-" ? -1 : 1);
            exponent -= fraction.Length;
            while (digits.IsZero == false && (digits % 10).IsZero)
                (digits, exponent) = (digits / 10, exponent + 1);

            return (digits, digits.IsZero ? 0 : exponent);
        }

        /// <summary>The decimal that is exactly digits × 10^exponent, or <c>false</c> where none is: past 96 bits or 28 places.</summary>
        static bool TryDecimal(BigInteger digits, long exponent, out decimal exact)
        {
            exact = 0;
            if (exponent > 28 && digits.IsZero == false || exponent < -28)
                return false;

            var unscaled = BigInteger.Abs(digits) * BigInteger.Pow(10, (int)Math.Max(exponent, 0));
            if (unscaled.GetBitLength() > 96)
                return false;

            exact = new decimal((int)(uint)(unscaled & uint.MaxValue), (int)(uint)(unscaled >> 32 & uint.MaxValue), (int)(uint)(unscaled >> 64), digits.Sign < 0, (byte)Math.Max(0, -exponent));
            return true;
        }

        static int SignificantDigits(string text)
        {
            var mantissa = text;
            var e = mantissa.IndexOfAny(new[] { 'e', 'E' });
            if (e >= 0)
                mantissa = mantissa.Substring(0, e);

            var digits = mantissa.Where(char.IsAsciiDigit).SkipWhile(c => c == '0').Count();
            return Math.Max(digits, 1);
        }

    }

}
