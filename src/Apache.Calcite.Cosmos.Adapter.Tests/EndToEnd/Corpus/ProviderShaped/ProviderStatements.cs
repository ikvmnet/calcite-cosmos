using System;
using System.Collections.Generic;
using System.Linq;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus.ProviderShaped
{

    /// <summary>
    /// Statements written as a provider that casts its parameters writes SQL (<c>DESIGN.md</c>, <i>Differential testing</i>):
    /// sixteen shapes, each described where it is written, over the store types it takes, every one written both ways an entity reaches
    /// the container, the traversals over the view alone, and conjunctions of one to three and of five to seven conditions
    /// that each compare with a <c>CAST(? AS T)</c>, which
    /// <c>RenderingPerQueryCostTests.TheProvidersStatementsAreRecorded</c> times.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>How such a provider writes.</b> Every typed parameter is <c>CAST(? AS T)</c> with its full store type, size,
    /// precision and scale kept; a row count alone takes a bare <c>?</c>, as Calcite's parser refuses a cast there. String
    /// constants are cast, <c>CAST('x' AS VARCHAR)</c>; the other literals are typed, <c>TIMESTAMP '…'</c>, <c>UUID '…'</c>.
    /// A JSON scalar is <c>CAST(JSON_VALUE(col, 'strict $.a') AS T)</c>, uncast for text, and an object or an array
    /// <c>JSON_QUERY(col, 'strict $.a')</c>. A count shaped as a 32-bit integer is <c>CAST(COUNT(*) AS INTEGER)</c>; an
    /// ascending order is written <c>NULLS FIRST</c>. A list of values is padded to a bucket by repeating its last, so that
    /// twelve become twenty parameters, Calcite's threshold for planning an <c>IN</c> as a join.
    /// </para>
    /// <para>
    /// <b>What it records today.</b> The graph admits no condition comparing with a cast parameter, and weakens those over
    /// the view's columns; it reads no accessor under a strict path. The census records the gap, and the timing what these
    /// statements' first plans pay.
    /// </para>
    /// </remarks>
    internal static class ProviderStatements
    {

        /// <summary>One condition a conjunction draws, its conditions each comparing with a cast parameter.</summary>
        static readonly string[] CastConditions =
        [
            "{Category} = CAST(? AS VARCHAR(100))",
            "{Price} > CAST(? AS DECIMAL(19, 4))",
            "{Stock} = CAST(? AS INTEGER)",
            "{Created} >= CAST(? AS TIMESTAMP(3))",
            "{Name} <> CAST(? AS VARCHAR(100))",
            "{Large} <= CAST(? AS BIGINT UNSIGNED)",
            "{Day} = CAST(? AS DATE)",
            "{Weight} < CAST(? AS DOUBLE)",
            "{Kind} = CAST(? AS VARCHAR(100))",
            "{Active} = CAST(? AS BOOLEAN)",
        ];

        /// <summary>The statements, both ways, in a fixed order.</summary>
        public static IReadOnlyList<ProviderStatement> All { get; } = [.. new[] { ProviderSchema.View, ProviderSchema.Document }.SelectMany(Of)];

        /// <summary>The statements of one way, each shape's in the map's order, then the conjunctions.</summary>
        static IEnumerable<ProviderStatement> Of(string way)
        {
            string Columns(string template) => System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)\}", m => ProviderSchema.Column(m.Groups[1].Value, way));
            string Select(string what = "{Id}") => $"SELECT {Columns(what)} FROM {ProviderSchema.From(way)}";
            ProviderStatement Where(int shape, string name, bool cast, params string[] conditions) =>
                new($"{shape}: {name}, {way}", shape, way, conditions.Length, cast, Select() + " WHERE " + string.Join(" AND ", conditions.Select(c => conditions.Length > 1 && c.Contains(" OR ", StringComparison.Ordinal) ? $"({Columns(c)})" : Columns(c))));

            // 1. Text compared with a cast parameter, and the null compensation of an inequality.
            yield return Where(1, "text equal to a cast parameter", true, "{Category} = CAST(? AS VARCHAR(100))");
            yield return Where(1, "text unequal, with the null compensation", true, "{Category} <> CAST(? AS VARCHAR(100)) OR {Category} IS NULL");
            yield return Where(1, "text equal to a cast parameter of no length", true, "{Name} = CAST(? AS VARCHAR)");
            yield return Where(1, "text ordered against a cast parameter", true, "{Name} >= CAST(? AS VARCHAR(100))");

            // 2. Numbers cast to their store types.
            yield return Where(2, "a decimal against a cast parameter", true, "{Price} > CAST(? AS DECIMAL(19, 4))");
            yield return Where(2, "an integer equal to a cast parameter", true, "{Stock} = CAST(? AS INTEGER)");
            yield return Where(2, "a small integer equal to an unsigned tiny parameter", true, "{Small} = CAST(? AS TINYINT UNSIGNED)");
            yield return Where(2, "a long against an unsigned long parameter", true, "{Large} <= CAST(? AS BIGINT UNSIGNED)");
            yield return Where(2, "a double against a cast parameter", true, "{Weight} < CAST(? AS DOUBLE)");
            yield return Where(2, "a boolean equal to a cast parameter", true, "{Active} = CAST(? AS BOOLEAN)");

            // 3. Temporal ranges.
            yield return Where(3, "a timestamp range of cast parameters", true, "{Created} >= CAST(? AS TIMESTAMP(3))", "{Created} < CAST(? AS TIMESTAMP(3))");
            yield return Where(3, "a time equal to a cast parameter", true, "{At} = CAST(? AS TIME(3))");
            yield return Where(3, "a date equal to a cast parameter", true, "{Day} = CAST(? AS DATE)");
            yield return Where(3, "a timestamp against a zoned parameter", true, "{Created} >= CAST(? AS TIMESTAMP WITH TIME ZONE)");

            // 4. Identifiers.
            yield return Where(4, "a UUID equal to a cast parameter", true, "{Ref} = CAST(? AS UUID)");
            yield return Where(4, "a UUID equal to a UUID literal", false, "{Ref} = UUID '123e4567-e89b-12d3-a456-426614174000'");

            // 5. Cast string literals and typed literals.
            yield return Where(5, "text equal to a cast string literal", false, "{Kind} = CAST('book' AS VARCHAR)");
            yield return Where(5, "a timestamp against a timestamp literal", false, "{Created} >= TIMESTAMP '2024-01-01 00:00:00.000'");
            yield return Where(5, "a time equal to a time literal", false, "{At} = TIME '10:30:00.000'");

            // 6. JSON read off the document, whatever way the entity is read.
            yield return Where(6, "a JSON scalar cast and compared with a cast parameter", true, "CAST(JSON_VALUE(\"p\".\"DOC\", 'strict $.Rating') AS INTEGER) >= CAST(? AS INTEGER)");
            yield return Where(6, "a JSON text equal to a cast parameter", true, "JSON_VALUE(\"p\".\"DOC\", 'strict $.Name') = CAST(? AS VARCHAR)");
            yield return new($"6: a JSON array projected, {way}", 6, way, 0, false, Select("JSON_QUERY(\"p\".\"DOC\", 'strict $.Tags')"));

            // 7. LIKE concatenations, unescaped, and a whole bound pattern.
            yield return Where(7, "starts with a bound value", true, "{Name} LIKE CAST(? AS VARCHAR(100)) || CAST('%' AS VARCHAR)");
            yield return Where(7, "contains a bound value", true, "{Name} LIKE CAST('%' AS VARCHAR) || CAST(? AS VARCHAR(100)) || CAST('%' AS VARCHAR)");
            yield return Where(7, "ends with a bound value", true, "{Name} LIKE CAST('%' AS VARCHAR) || CAST(? AS VARCHAR(100))");
            yield return Where(7, "a whole bound pattern with an escape", true, "{Name} LIKE CAST(? AS VARCHAR(100)) ESCAPE '\\'");

            // 8. String functions.
            yield return Where(8, "LOWER compared with a cast parameter", true, "LOWER({Name}) = CAST(? AS VARCHAR(100))");
            yield return Where(8, "UPPER compared with a cast parameter", true, "UPPER({Name}) = CAST(? AS VARCHAR(100))");
            yield return Where(8, "POSITION of a cast parameter from a cast parameter", true, "POSITION(CAST(? AS VARCHAR(100)) IN {Name} FROM CAST(? AS INTEGER)) > 0");
            yield return Where(8, "TRIM of a character", true, "TRIM(BOTH 'c' FROM {Name}) = CAST(? AS VARCHAR(100))");
            yield return Where(8, "text concatenated with a cast parameter", true, "{Name} || CAST(? AS VARCHAR) = CAST(? AS VARCHAR(100))");

            // 9. A list padded to twenty cast parameters.
            yield return Where(9, "a list padded to twenty", true, "{Stock} IN (" + string.Join(", ", Enumerable.Repeat("CAST(? AS INTEGER)", 20)) + ")");
            yield return Where(9, "a text list of three", true, "{Category} IN (CAST(? AS VARCHAR(100)), CAST(? AS VARCHAR(100)), CAST(? AS VARCHAR(100)))");

            // 10. A page, with bare parameters only there.
            yield return new($"10: a page ordered nulls first, {way}", 10, way, 0, false, Select() + $" ORDER BY {Columns("{Price}")} NULLS FIRST OFFSET ? ROWS FETCH NEXT ? ROWS ONLY");
            yield return new($"10: a filtered page ordered descending, {way}", 10, way, 1, true,
                Select() + $" WHERE {Columns("{Category}")} = CAST(? AS VARCHAR(100)) ORDER BY {Columns("{Created}")} DESC NULLS LAST FETCH FIRST ? ROWS ONLY");

            // 11. A count shaped as a 32-bit integer.
            yield return new($"11: a count cast to an integer, {way}", 11, way, 1, true, Select("CAST(COUNT(*) AS INTEGER)") + $" WHERE {Columns("{Category}")} = CAST(? AS VARCHAR(100))");
            yield return new($"11: a count of everything, {way}", 11, way, 0, false, Select("CAST(COUNT(*) AS INTEGER)"));

            // 12. Geography.
            yield return Where(12, "a distance under a cast parameter", true, "CLR_ST_GEOG_DISTANCE({Location}, CAST(? AS GEOMETRY)) < CAST(? AS DOUBLE)");
            yield return Where(12, "within a cast distance", true, "CLR_ST_GEOG_DWITHIN({Location}, CAST(? AS GEOMETRY), CAST(? AS DOUBLE))");
            yield return new($"12: ordered by a distance, {way}", 12, way, 0, false,
                Select() + $" ORDER BY {Columns("CLR_ST_GEOG_DISTANCE({Location}, CAST(? AS GEOMETRY))")} FETCH FIRST ? ROWS ONLY");

            // 13. A part of a date compared with a cast parameter.
            yield return Where(13, "the year compared with a cast parameter", true, "EXTRACT(YEAR FROM {Created}) = CAST(? AS INTEGER)");
            yield return Where(13, "the month compared with a cast parameter", true, "EXTRACT(MONTH FROM {Day}) = CAST(? AS INTEGER)");

            // 14. The bit and shift emulations.
            yield return Where(14, "a bit tested with a cast parameter", true, "BITAND({Flags}, CAST(? AS INTEGER)) <> 0");
            yield return Where(14, "a left shift as a power of two", true, "CAST(CAST({Flags} AS DOUBLE) * POWER(2, CAST(? AS INTEGER)) AS INTEGER) > CAST(? AS INTEGER)");
            yield return Where(14, "a right shift as a power of two", true, "CAST(FLOOR(CAST({Flags} AS DOUBLE) / POWER(2, CAST(? AS INTEGER))) AS INTEGER) = CAST(? AS INTEGER)");
            yield return Where(14, "a boolean exclusive or", true, "BITXOR(CASE WHEN {Active} THEN 1 ELSE 0 END, CASE WHEN {Category} = CAST(? AS VARCHAR(100)) THEN 1 ELSE 0 END) = 1");

            // 15. Arithmetic beside a parameter.
            yield return Where(15, "a product with a cast parameter", true, "{Price} * CAST(? AS DECIMAL(19, 4)) > CAST(? AS DECIMAL(19, 4))");
            yield return Where(15, "a sum with a cast parameter", true, "{Stock} + CAST(? AS INTEGER) < CAST(? AS INTEGER)");

            // 16. Traversals, over the view alone: over the document the provider reads an array as JSON_QUERY's JSON text,
            // which is no collection to unnest.
            if (way == ProviderSchema.View)
            {
                yield return new($"16: a traversal with its ordinality, {way}", 16, way, 0, false,
                    $"SELECT {Columns("{Id}")}, \"t\".\"value\", \"t\".\"ordinality\" FROM {ProviderSchema.From(way)} CROSS JOIN UNNEST({Columns("{Tags}")}) WITH ORDINALITY AS \"t\"(\"value\", \"ordinality\")");
                yield return new($"16: an outer traversal, {way}", 16, way, 0, false,
                    $"SELECT {Columns("{Id}")}, \"t\".\"value\" FROM {ProviderSchema.From(way)} LEFT JOIN UNNEST({Columns("{Tags}")}) AS \"t\"(\"value\") ON TRUE");
            }

            // The conjunctions the timing records: one to three, and five to seven, conditions each comparing with a cast parameter.
            foreach (var k in new[] { 1, 2, 3, 5, 6, 7 })
                for (var start = 0; start < 3; start++)
                    yield return Where(0, $"{k} conditions from {start}", true, [.. Enumerable.Range(0, k).Select(i => CastConditions[(start * 3 + i) % CastConditions.Length])]);
        }

        /// <summary>The bound <c>LIKE</c> concatenation the timing records beside the conjunctions: shape 7's prefix.</summary>
        public static IEnumerable<ProviderStatement> BoundLike => All.Where(s => s.Shape == 7 && s.Name.StartsWith("7: starts with a bound value", StringComparison.Ordinal));

    }

}
