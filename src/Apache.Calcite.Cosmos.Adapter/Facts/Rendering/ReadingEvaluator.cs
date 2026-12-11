using System;
using System.Linq;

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
