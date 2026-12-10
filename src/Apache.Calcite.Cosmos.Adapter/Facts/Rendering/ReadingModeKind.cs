namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// What a mode a row states of an evaluator of a SQL type says (<see cref="ReadingMode"/>): how the evaluator reads,
    /// compares, raises over, parses or places a value, each shown by the measurement of the row that states it, so that the
    /// evaluator applies it to a concrete value rather than choosing it by the type's name.
    /// </summary>
    internal enum ReadingModeKind
    {

        /// <summary>How a number is read and compared: by its value within the type's range, by its double, or by its float.</summary>
        NumberReads,

        /// <summary>The box <c>RETURNING</c> reads a number in, an int's or a long's, raising over a number the reader holds in another.</summary>
        NumberBox,

        /// <summary>A boolean compared as itself.</summary>
        BooleanPoint,

        /// <summary><c>RETURNING</c> raising over a number the service returns as digits alone, where it reads every other number.</summary>
        RaisesOverDigits,

        /// <summary>The rendering parsed as an integer within the type's range, raising past it and over any other text.</summary>
        Saturates,

        /// <summary>
        /// The magnitude from which a double's unit in the last place is whole, from which the number read may have been rounded
        /// as a double, so that no window a unit wide holds around a bound there.
        /// </summary>
        RoundsFrom,

        /// <summary>The rendering parsed as a decimal, a literal compared with it cast to scale zero.</summary>
        ParsesDecimal,

        /// <summary>Beside the parse, the <c>DECIMAL</c> column's reading, which the loader writes as the same reading.</summary>
        DecimalColumn,

        /// <summary>Text shaped as a timestamp read as one rather than parsed as a number.</summary>
        ReadsTimestamp,

        /// <summary>The magnitude up to which a double holds every integer, past which a number's double and its digits part.</summary>
        ExactTo,

        /// <summary>The units a number's rendering may start with, from the first to the last of a range.</summary>
        FirstUnits,

    }

}
