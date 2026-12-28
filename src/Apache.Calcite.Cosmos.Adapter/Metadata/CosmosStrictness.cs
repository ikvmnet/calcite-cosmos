using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Facts.Saturation;

using org.apache.calcite.plan;

namespace Apache.Calcite.Cosmos.Adapter.Metadata
{

    /// <summary>
    /// What Calcite answers null for where an operand, or the path a reading reads, is null: the one reader of Calcite's
    /// declared null policy and the two strictness rows into the rendering graph's <c>strictop</c> and <c>strictreader</c>
    /// rows (<c>RenderingDefinition.StrictOperators</c>, <c>StrictReaders</c>).
    /// </summary>
    /// <remarks>
    /// One row an operator the universe holds (<see cref="CosmosOperatorUniverse.All"/>), under each name the loader reads
    /// its call by (<see cref="CosmosPredicateLoader.Spellings"/>): its key, and a trim's flags, a cast's and a choice's own
    /// readings; strict where Calcite declares <c>Strong.Policy.ANY</c> of it or the row measured its key, and not
    /// otherwise. Nothing is combined here. A key is one operator's, so its row is that operator's alone: the datetime
    /// <c>EXTRACT</c> is strict as Calcite declares it, beside the XML one, which is not, and MSSQL's <c>CONVERT</c> beside
    /// the others of its name. The theory's lattice meets the rows of a reading several operators share, the cast from text
    /// to text every operator of kind <c>CAST</c> or <c>SAFE_CAST</c> is read as among them, so such a reading is strict
    /// only where every operator it may stand for is. A call nothing names is strict in nothing, which drops a presence
    /// test from a weakening and no rows.
    /// </remarks>
    internal static class CosmosStrictness
    {

        /// <summary>The row of the functions measured null over a null operand.</summary>
        public const string Functions = "Calcite.ListedFunctionsAreNullOverANullOperand";

        /// <summary>The row of the readings measured null over an absent path.</summary>
        public const string Readings = "Calcite.ReadingsAreNullOverAnAbsentPath";

        /// <summary>Each operator, by every name the IR reads it by, and whether Calcite declares or was measured null over a null operand.</summary>
        public static IReadOnlyList<(string Name, bool Strict)> Operators { get; } = Read(CosmosAxioms.Get(Functions).Subjects!);

        /// <summary>
        /// Every reader, in <c>PredicateAtom</c>'s spelling, measured null over an absent path; a raw reading's measured
        /// through each of its columns, so each column's reading of it too (rawtyped).
        /// </summary>
        public static IReadOnlyList<string> Readers { get; } =
        [
            .. CosmosAxioms.Get(Readings).Subjects!,
            .. CosmosAxioms.Get(Readings).Subjects!
                .Where(reader => reader == PredicateAtom.RawReader || reader.EndsWith(":" + PredicateAtom.RawReader, System.StringComparison.Ordinal))
                .SelectMany(reader => PredicateAtom.RawColumns.Select(column => PredicateAtom.InColumn(reader, column))),
        ];

        static IReadOnlyList<(string Name, bool Strict)> Read(IReadOnlyList<string> measured) =>
            [.. CosmosOperatorUniverse.All
                .SelectMany(op => CosmosPredicateLoader.Spellings(op)
                    .Select(name => (name, Strong.policy(op) == Strong.Policy.ANY || measured.Contains(CosmosPredicateLoader.NameOf(op)))))
                .Distinct()];

    }

}
