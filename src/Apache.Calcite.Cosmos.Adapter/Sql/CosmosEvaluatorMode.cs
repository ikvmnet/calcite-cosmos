using Apache.Calcite.Cosmos.Facts.Rendering;

namespace Apache.Calcite.Cosmos.Adapter.Sql
{

    /// <summary>
    /// A mode a <c>Calcite</c> or <c>Service</c> row states of an evaluator of a SQL type
    /// (<see cref="CosmosAxiomRows.ReadEvaluatorModes"/>), shown by the row's measurement: how the evaluator of that type reads,
    /// compares, raises over, parses or places a value. It is keyed by the evaluator and the type's whole spelling together,
    /// never by the type alone, and every reading a row names that evaluator of that type for carries it in its evaluator
    /// (<see cref="ReadingEvaluator.Modes"/>).
    /// </summary>
    /// <param name="Evaluator">The evaluator.</param>
    /// <param name="Type">The SQL type it evaluates a value of, as the rows naming it spell it; empty for one that takes none.</param>
    /// <param name="Mode">The mode.</param>
    internal sealed record CosmosEvaluatorMode(CalciteEvaluator Evaluator, string Type, ReadingMode Mode);

}
