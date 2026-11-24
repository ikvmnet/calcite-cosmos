using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Facts.Saturation;

using Eggnog;

namespace Apache.Calcite.Cosmos.Facts.Rendering
{

    /// <summary>
    /// Where each reader's answer changes, as host data: the <c>edges</c> rows S's <c>partition</c> rule applies. A reader
    /// with no row is cut nowhere, so an atom read by it is never evaluated and stays unproven. A cast's keys are the casts
    /// a row measured (<c>measuredcast</c>, h15b), its edges its target type's.
    /// </summary>
    /// <remarks>
    /// Text and the cast of a raw value to text answer at the literals and at a number's double, the last as each of its
    /// columns does (<c>Calcite.CastOfARawValueToText</c>), since the service holds a number as its double
    /// (<c>Service.NumbersBeyondLongCompareAsDoubles</c>) and returns a whole one within a long as its digits
    /// (<c>Service.IntegralNumbersReadBackAsHeld</c>); raw at a number's double too, which the box
    /// of a number not written as a long compares (<c>Calcite.RawNullIsSqlNull</c>). An integer type raises past its limits, and a cast to one
    /// truncates within one of a literal and saturates at them. A double compares doubles, and so does the service a
    /// number it holds as one, an integer type's column a number not written as an integer (<c>CosmosJson.GetInteger</c>),
    /// and <c>DECIMAL</c> one it renders; and a parse of the rendering reads the literal's text as the literal, an integer
    /// type's a fraction whose double is whole as that double's digits too, so it is cut at the literal's double. A numeric
    /// cast of the raw value has no key, since no <c>Calcite.*</c> row measures one: over a <c>VARIANT</c> Calcite raises
    /// on a number beyond the type, and over an <c>ANY</c> wraps a long beyond an int.
    /// </remarks>
    internal static class ReaderEdgesTable
    {

        static ReaderEdges Row(params CutKind[] edges) => new(ValueSet.From(edges), ValueSet<string>.Empty);

        static ReaderEdges Limits(string type, params CutKind[] edges) =>
            PredicateAtom.IntegerLimits(type) is var (least, most) ? new(ValueSet.From(edges), ValueSet.Of(JsonValues.Of(least), JsonValues.Of(most))) : Row(edges);

        /// <summary>A row cut at a number beside its own: where a reading's order of two values turns.</summary>
        static ReaderEdges Turning(ReaderEdges row, decimal at) => row with { Boundaries = row.Boundaries.Union(ValueSet.Of(JsonValues.Of(at))) };

        /// <summary>
        /// Each reading's edges but a cast's, in no column; and a parameter's reading of each type a typed reading is of, its
        /// edges that typed reading's, Calcite typing a parameter as its comparand (3B). No <c>typed:</c> reading is of a
        /// <c>UUID</c>, a <c>DATE</c>, a <c>TIMESTAMP</c>, a <c>VARIANT</c> or an <c>ANY</c>, so a parameter of none of them
        /// has a reading here, a kind, or a pair.
        /// </summary>
        public static IReadOnlyDictionary<string, ReaderEdges> Readings { get; } = WithParameters(new Dictionary<string, ReaderEdges>
        {
            [PredicateAtom.TextReader] = Row(CutKind.Double),
            [PredicateAtom.RawReader] = Row(CutKind.Double),
            [PredicateAtom.TypedReader("BOOLEAN")] = Row(),
            // A computed text place's (h10), read as text.
            [PredicateAtom.TypedReader("VARCHAR")] = Row(),
            [PredicateAtom.TypedReader("CHAR")] = Row(),
            // A JSON_QUERY's (G8): its answer changes with the class alone (Calcite.JsonQueryAnswersStructureOnly).
            [PredicateAtom.QueryReader] = Row(),
            // Two TINYINT values compare as unsigned bytes, a value below 0 above every other (Calcite.ScalarsCompareByValue), so
            // a pair of them turns at 0.
            [PredicateAtom.TypedReader("TINYINT")] = Turning(Limits("TINYINT", CutKind.Double), 0),
            [PredicateAtom.TypedReader("SMALLINT")] = Limits("SMALLINT", CutKind.Double),
            [PredicateAtom.TypedReader("INTEGER")] = Limits("INTEGER", CutKind.Double),
            // A BIGINT column reads a number written with a point as its double, every integer within 2^53 of zero its own and
            // the next past it, 2^53 + 1, the first that is not, so a pair of such a number and an integer turns there.
            [PredicateAtom.TypedReader("BIGINT")] = Turning(Turning(Limits("BIGINT", CutKind.Double), -(PathCell.OwnDoubles + 1)), PathCell.OwnDoubles + 1),
            [PredicateAtom.TypedReader("FLOAT")] = Row(CutKind.Double),
            [PredicateAtom.TypedReader("REAL")] = Row(CutKind.Double),
            [PredicateAtom.TypedReader("DOUBLE")] = Row(CutKind.Double),
            [PredicateAtom.TypedReader("DECIMAL")] = Row(CutKind.Double, CutKind.Rendering),
        });

        /// <summary>The readings given, and beside each typed reading of a type, that type's parameter's, with its edges.</summary>
        static Dictionary<string, ReaderEdges> WithParameters(Dictionary<string, ReaderEdges> readings)
        {
            foreach (var (reader, edges) in readings.Where(r => r.Key.StartsWith("typed:", System.StringComparison.Ordinal)).ToList())
                readings[PredicateAtom.ParameterReader(reader.Substring("typed:".Length))] = edges;

            return readings;
        }

        /// <summary>
        /// A cast's edges by its target type, data per type: the cast to text's, the text's parse as a boolean, a boolean read
        /// as itself (<c>Calcite.CastToBooleanParses</c>), and a number's parse, an integer type's within its limits.
        /// </summary>
        public static IReadOnlyDictionary<string, ReaderEdges> CastTargets { get; } = new Dictionary<string, ReaderEdges>
        {
            ["VARCHAR"] = Row(CutKind.Double),
            ["BOOLEAN"] = Row(),
            ["INTEGER"] = Limits("INTEGER", CutKind.Double, CutKind.Rendering),
            ["BIGINT"] = Limits("BIGINT", CutKind.Double, CutKind.Rendering),
            ["DOUBLE"] = Row(CutKind.Double, CutKind.Rendering),
        };

        /// <summary>
        /// Every reading's edges, a cast's for each cast a row measured (<c>measuredcast</c>) by its target type, and each in
        /// every column a raw reading is read through.
        /// </summary>
        public static IReadOnlyDictionary<string, ReaderEdges> Of(IEnumerable<(string Target, string Reader, string Row)> casts)
        {
            var rows = new Dictionary<string, ReaderEdges>(Readings);
            foreach (var (target, reader, _) in casts)
                if (CastTargets.TryGetValue(target, out var edges))
                    rows[PredicateAtom.CastReader(target, reader)] = edges;

            return InColumns(rows);
        }

        /// <summary>
        /// A raw reading read through one column (rawtyped) is cut where the union is: each column's answer changes there or
        /// nowhere, a column no row measured reading as the union (<see cref="PredicateAtom.UnionColumns"/>).
        /// </summary>
        static Dictionary<string, ReaderEdges> InColumns(Dictionary<string, ReaderEdges> rows)
        {
            foreach (var (reader, edges) in rows.Where(r => PredicateAtom.IsRaw(r.Key) || r.Key.EndsWith(":" + PredicateAtom.RawReader, System.StringComparison.Ordinal)).ToList())
                foreach (var column in PredicateAtom.Columns)
                    rows[PredicateAtom.InColumn(reader, column)] = edges;

            return rows;
        }

    }

}
