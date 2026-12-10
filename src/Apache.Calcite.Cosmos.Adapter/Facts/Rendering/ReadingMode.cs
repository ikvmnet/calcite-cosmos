using System;
using System.Globalization;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// A mode a row states of an evaluator of a SQL type (<see cref="ReadingEvaluator.Modes"/>), keyed by the evaluator and the
    /// type together, since two evaluators of one type read it otherwise: what it is, and the value it carries where it carries
    /// one, a way of reading a number, a box, a magnitude or a range of units.
    /// </summary>
    /// <param name="Kind">What the mode says.</param>
    /// <param name="Value">What it carries, spelled as the theory's digest reads it; empty where it carries nothing.</param>
    internal readonly record struct ReadingMode(ReadingModeKind Kind, string Value) : IComparable<ReadingMode>
    {

        /// <summary>The ways a number is read (<see cref="ReadingModeKind.NumberReads"/>): by its value within the type's range, its double or its float.</summary>
        public const string ByValue = "value", ByDouble = "double", ByFloat = "float";

        /// <summary>The boxes <c>RETURNING</c> reads a number in (<see cref="ReadingModeKind.NumberBox"/>).</summary>
        public const string IntBox = "int", LongBox = "long";

        /// <summary>A boolean compared as itself.</summary>
        public static readonly ReadingMode BooleanPoint = new(ReadingModeKind.BooleanPoint, "");

        /// <summary><c>RETURNING</c> raising over a number the service returns as digits alone.</summary>
        public static readonly ReadingMode RaisesOverDigits = new(ReadingModeKind.RaisesOverDigits, "");

        /// <summary>The rendering parsed as an integer within the type's range.</summary>
        public static readonly ReadingMode Saturates = new(ReadingModeKind.Saturates, "");

        /// <summary>The rendering parsed as a decimal.</summary>
        public static readonly ReadingMode ParsesDecimal = new(ReadingModeKind.ParsesDecimal, "");

        /// <summary>The <c>DECIMAL</c> column's reading beside the parse.</summary>
        public static readonly ReadingMode DecimalColumn = new(ReadingModeKind.DecimalColumn, "");

        /// <summary>Text shaped as a timestamp read as one.</summary>
        public static readonly ReadingMode ReadsTimestamp = new(ReadingModeKind.ReadsTimestamp, "");

        /// <summary>A number read one way: <see cref="ByValue"/>, <see cref="ByDouble"/> or <see cref="ByFloat"/>.</summary>
        public static ReadingMode NumberReads(string way) => new(ReadingModeKind.NumberReads, way);

        /// <summary>A number read in one box: <see cref="IntBox"/> or <see cref="LongBox"/>.</summary>
        public static ReadingMode NumberBox(string box) => new(ReadingModeKind.NumberBox, box);

        /// <summary>Rounded as a double from the magnitude where its unit is whole.</summary>
        public static ReadingMode RoundsFrom(decimal magnitude) => new(ReadingModeKind.RoundsFrom, magnitude.ToString(CultureInfo.InvariantCulture));

        /// <summary>A double holding every integer up to the magnitude.</summary>
        public static ReadingMode ExactTo(decimal magnitude) => new(ReadingModeKind.ExactTo, magnitude.ToString(CultureInfo.InvariantCulture));

        /// <summary>A number's rendering starting with a unit from the first to the last.</summary>
        public static ReadingMode FirstUnits(char first, char last) => new(ReadingModeKind.FirstUnits, first + ".." + last);

        /// <summary>The magnitude a <see cref="ReadingModeKind.RoundsFrom"/> or <see cref="ReadingModeKind.ExactTo"/> mode carries; <c>null</c> for any other.</summary>
        public decimal? Magnitude => Kind is ReadingModeKind.RoundsFrom or ReadingModeKind.ExactTo ? decimal.Parse(Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;

        /// <summary>The first and the last unit a <see cref="ReadingModeKind.FirstUnits"/> mode carries; <c>null</c> for any other.</summary>
        public (char First, char Last)? Units => Kind == ReadingModeKind.FirstUnits ? (Value[0], Value[^1]) : null;

        /// <inheritdoc />
        public int CompareTo(ReadingMode other) => Kind != other.Kind ? Kind.CompareTo(other.Kind) : string.CompareOrdinal(Value, other.Value);

        /// <summary>The mode spelled by its kind, and its value after <c>=</c> where it carries one.</summary>
        public override string ToString() => Value.Length == 0 ? Kind.ToString() : Kind + "=" + Value;

    }

}
