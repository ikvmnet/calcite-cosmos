using System;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// The evaluator a row names for a reading (<c>calciteevaluator</c>, G7), with the SQL type it evaluates a value of where
    /// it takes one (<see cref="CalciteEvaluator.Typed"/>, <see cref="CalciteEvaluator.NumberCast"/>), and the kinds of value
    /// Calcite's type system says that type holds (<c>CosmosRendering.ReadTypeKinds</c>); none otherwise. Beside them, the
    /// modes rows state of the evaluator of its type (<see cref="Modes"/>).
    /// </summary>
    /// <param name="Evaluator">The evaluator.</param>
    /// <param name="Type">The SQL type it evaluates a value of; empty where it takes none.</param>
    /// <param name="Kinds">The kinds of value the type holds, as the type system's families say; none where it takes no type.</param>
    internal readonly record struct ReadingEvaluator(CalciteEvaluator Evaluator, string Type, ValueSet<string> Kinds) : IComparable<ReadingEvaluator>
    {

        /// <summary>
        /// The modes rows state of the evaluator of its type, keyed by the two together and never by the type alone
        /// (<c>CosmosAxiomRows.ReadCalciteEvaluators</c>), so that every reading a row names it for carries the same; none where
        /// no row states one.
        /// </summary>
        public ValueSet<ReadingMode> Modes { get; init; } = ValueSet<ReadingMode>.Empty;

        /// <summary>
        /// Why the evaluator cannot be read as its modes say, or <c>null</c> where it can: a type no row states a mode of, a type
        /// spelled with its precision among them; two modes of one kind; a mode it has no reading for beside the others; a
        /// typed reading of a type that holds numbers whose rows state no way of reading one, which would answer a raise alone
        /// over a number its column reads; and a number cast whose rows state no parse or two, or no rounding from where a
        /// double's unit is whole, which the service's read-back gives every parse. Each would otherwise be evaluated as though
        /// the rows said less, or said what they do not.
        /// </summary>
        public string? Unreadable()
        {
            if (Type.Length > 0 && Modes.Count == 0)
                return "of a type no row states a mode of";

            if (Modes.AsEnumerable().GroupBy(mode => mode.Kind).FirstOrDefault(kind => kind.Count() > 1) is { } twice)
                return $"which reads one {twice.Key} where its rows state {twice.Count()}";

            foreach (var mode in Modes.AsEnumerable())
                if (Reads(mode) == false)
                    return $"which has no reading for {mode}";

            if (Evaluator == CalciteEvaluator.Typed && HoldsNumbers && Modes.AsEnumerable().Any(mode => mode.Kind == ReadingModeKind.NumberReads) == false)
                return $"which reads one {ReadingModeKind.NumberReads} where its rows state 0";

            return Evaluator != CalciteEvaluator.NumberCast ? null
                : Modes.AsEnumerable().Count(Parses) is var parses and not 1 ? $"which reads one parse where its rows state {parses}"
                : Modes.AsEnumerable().Any(mode => mode.Kind == ReadingModeKind.RoundsFrom) ? null : $"which reads one {ReadingModeKind.RoundsFrom} where its rows state 0";
        }

        /// <summary>
        /// Whether the evaluator reads a mode beside the others its rows state: the text and the raw value's cast to it the
        /// first units; the typed one, where its type holds numbers, how a number is read and the box <c>RETURNING</c> reads,
        /// and where it holds booleans the boolean point, the raise over digits where a number is read some way and in no box,
        /// which reads digits, and the exact integers where by its value; the number cast a number read by its value, its
        /// parse, where it rounds from and the <c>DECIMAL</c> column, the timestamp read beside a parse within the type or of
        /// a decimal, and the exact integers beside a decimal's; any other none.
        /// </summary>
        bool Reads(ReadingMode mode) => Evaluator switch
        {
            CalciteEvaluator.Text or CalciteEvaluator.RawText => mode.Kind == ReadingModeKind.FirstUnits,
            CalciteEvaluator.Typed => mode.Kind switch
            {
                ReadingModeKind.NumberReads or ReadingModeKind.NumberBox => HoldsNumbers,
                ReadingModeKind.BooleanPoint => Kinds.Contains(JsonValues.BooleanType),
                ReadingModeKind.RaisesOverDigits => (Modes.Contains(ReadingMode.ByValue) || Modes.Contains(ReadingMode.ByDouble) || Modes.Contains(ReadingMode.ByFloat))
                    && Modes.AsEnumerable().Any(other => other.Kind == ReadingModeKind.NumberBox) == false,
                ReadingModeKind.ExactTo => Modes.Contains(ReadingMode.ByValue),
                _ => false,
            },
            CalciteEvaluator.NumberCast => mode == ReadingMode.ByValue || Parses(mode) || mode.Kind is ReadingModeKind.RoundsFrom or ReadingModeKind.DecimalColumn
                || mode.Kind == ReadingModeKind.ReadsTimestamp && (Modes.Contains(ReadingMode.Saturates) || Modes.Contains(ReadingMode.ParsesDecimal))
                || mode.Kind == ReadingModeKind.ExactTo && Modes.Contains(ReadingMode.ParsesDecimal),
            _ => false,
        };

        /// <summary>Whether the type holds numbers, as the type system's families say.</summary>
        bool HoldsNumbers => Kinds.AsEnumerable().Any(JsonValues.Numbers.Contains);

        /// <summary>Whether a mode is a number cast's parse: within the type, of a double or of a decimal.</summary>
        static bool Parses(ReadingMode mode) => mode == ReadingMode.Saturates || mode == ReadingMode.ByDouble || mode == ReadingMode.ParsesDecimal;

        /// <inheritdoc />
        /// <remarks>
        /// Every mode is read, mode by mode, since a set keeps one of two values that compare equal: two evaluators apart in a
        /// mode alone would otherwise be one, where <see cref="ReadingRows.Join"/> must refuse them.
        /// </remarks>
        public int CompareTo(ReadingEvaluator other) => Evaluator != other.Evaluator ? Evaluator.CompareTo(other.Evaluator)
            : string.CompareOrdinal(Type, other.Type) is var byType and not 0 ? byType
            : string.CompareOrdinal(string.Join(",", Kinds), string.Join(",", other.Kinds)) is var byKinds and not 0 ? byKinds
            : Modes.AsEnumerable().Zip(other.Modes.AsEnumerable(), (a, b) => a.CompareTo(b)).FirstOrDefault(byMode => byMode != 0) is var byMode and not 0 ? byMode
            : Modes.Count.CompareTo(other.Modes.Count);

        /// <summary>
        /// The evaluator spelled by its name, its type in parentheses where it takes one, its kinds in braces where it holds
        /// any, and its modes in brackets where a row states any, so two that differ in their kinds or their modes alone are
        /// spelled apart, as the theory's digest reads them.
        /// </summary>
        public override string ToString() => (Type.Length == 0 ? Evaluator.ToString() : Evaluator + "(" + Type + ")") + (Kinds.Count == 0 ? "" : "{" + string.Join(",", Kinds) + "}")
            + (Modes.Count == 0 ? "" : "[" + string.Join(",", Modes) + "]");

    }

}
