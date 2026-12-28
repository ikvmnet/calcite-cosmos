using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.schema;
using org.apache.calcite.sql.type;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    public partial class CosmosDifferentialTests
    {

        // ── Operators that share a name or a kind with another ──────────────────────────────────────────────────────────

        /// <summary>Types each member the statements read, <c>b</c> a boolean where it is present and <c>w</c> a boolean or null, so that a form over one is proved wherever it may be.</summary>
        const string OperatorsSchema = """
            { "type": "object", "required": ["name", "text", "n", "m", "g"], "properties": {
              "name": { "type": "string" }, "text": { "type": "string" }, "g": { "type": "string" },
              "n": { "type": "integer", "minimum": -2147483648, "maximum": 2147483647 }, "m": { "type": "integer", "minimum": 0, "maximum": 9 },
              "b": { "type": "boolean" }, "w": { "type": ["boolean", "null"] } } }
            """;

        static readonly CosmosContainerMetadata Operators = new CosmosContainerMetadata("operators", ["/category"])
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(OperatorsSchema)!));

        /// <summary>
        /// Names one letter's case apart; texts that hold a JSON array, an object, a string and no JSON; the greatest and the
        /// least <c>INTEGER</c>; a divisor of zero; booleans true, false and absent, and one null; arrays of one to three; a
        /// value of each kind and none; arrays of strings, some of them JSON; and a number and a text at a member named
        /// <c>名</c>, under <c>k</c> and <c>t</c>.
        /// </summary>
        static readonly string[] OperatorsDocuments =
        [
            """{ "id": "o1", "category": "a", "name": "Apple", "text": "[\"x\",\"y\"]", "n": 2147483647, "m": 3, "g": "p", "b": true, "w": true, "tags": ["a", "b", "c"], "v": "text", "lines": ["{\"a\":1}", "x", "[5]"], "k": { "\u540d": 7 }, "t": { "\u540d": "ab" } }""",
            """{ "id": "o2", "category": "a", "name": "apple", "text": "[]", "n": 7, "m": 2, "g": "p", "w": null, "tags": ["b", "a"], "v": 12.5, "lines": ["{\"a\":\"y\"}"], "k": { "\u540d": 4 }, "t": { "\u540d": "Zz" } }""",
            """{ "id": "o3", "category": "a", "name": "APRICOT", "text": "{\"x\":1}", "n": -7, "m": 1, "g": "q", "b": false, "w": false, "tags": ["a"], "v": { "a": 7 }, "lines": [], "k": { "\u540d": -3 }, "t": { "\u540d": "b" } }""",
            """{ "id": "o4", "category": "b", "name": "banana", "text": "\"x\"", "n": 8, "m": 4, "g": "q", "b": true, "w": true, "tags": ["c", "c"], "v": [1], "lines": null }""",
            """{ "id": "o5", "category": "b", "name": "grape", "text": "no array", "n": -2147483648, "m": 0, "g": "r", "tags": ["b"], "k": { "\u540d": 0 }, "t": { "\u540d": "" } }""",
        ];

        static readonly Lazy<Task<IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>>> OperatorsContainers = new(() => SeededOnce(async (database, token) =>
        [
            (Operators, await Seed(database, Operators.Name, OperatorsDocuments, token)),
            (Places, await Seed(database, Places.Name, PlacesDocuments, token)),
        ]));

        static readonly CosmosContainerMetadata Places = new("places", ["/category"]);

        /// <summary>
        /// A point, a polygon, a null, nothing and a scalar at <c>g</c>; the text of a point, an object and nothing at
        /// <c>t</c>; and an id whose text is JSON.
        /// </summary>
        static readonly string[] PlacesDocuments =
        [
            """{ "id": "g1", "category": "a", "g": { "type": "Point", "coordinates": [1.5, 2.5] }, "t": "{\"type\":\"Point\",\"coordinates\":[1.5,2.5]}" }""",
            """{ "id": "g2", "category": "a", "g": { "type": "Polygon", "coordinates": [[[0, 0], [3, 0], [3, 3], [0, 3], [0, 0]]] }, "t": { "type": "Point", "coordinates": [1.5, 2.5] } }""",
            """{ "id": "g3", "category": "b", "g": null, "t": null }""",
            """{ "id": "g4", "category": "b" }""",
            """{ "id": "g5", "category": "b", "g": 5 }""",
            """{ "id": "{\"x\":1}", "category": "b" }""",
        ];

        /// <summary>
        /// A statement an operator of a shared name or kind is asked through, read from <c>operators</c> as <c>c</c>.
        /// </summary>
        /// <param name="Shared">What the operator shares, and with which.</param>
        /// <param name="Fun">The function libraries the connection names, or none.</param>
        /// <param name="Conformance">The conformance the connection names, or none.</param>
        /// <param name="Sql">The statement.</param>
        /// <param name="Raises">Whether Calcite fails on it, over these documents.</param>
        /// <param name="Stated">The rows it answers, for a function the service alone computes, of which Calcite holds no answer.</param>
        /// <param name="Ordered">Whether the statement orders its rows, which are then compared in their order.</param>
        /// <param name="Fails">The failure the adapter's reading is known to raise where Calcite answers, pinned until it is fixed.</param>
        sealed record OperatorStatement(string Shared, string? Fun, string? Conformance, string Sql, bool Raises = false, string[]? Stated = null, bool Ordered = false, string? Fails = null);

        static IEnumerable<OperatorStatement> OperatorStatements()
        {
            const string From = " FROM \"operators\" AS c";
            const string Name = "JSON_VALUE(c.\"DOC\", '$.name')";
            const string N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)";
            const string M = "JSON_VALUE(c.\"DOC\", '$.m' RETURNING INTEGER)";
            const string B = "JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN)";
            const string W = "JSON_VALUE(c.\"DOC\", '$.w' RETURNING BOOLEAN)";
            const string G = "JSON_VALUE(c.\"DOC\", '$.g')";
            const string Tags = "JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)";
            const string Parsed = "\"StringToArray\"(JSON_VALUE(c.\"DOC\", '$.text'))";

            const string ILike = "ILIKE is of LIKE's kind";
            foreach (var pattern in new[] { "a%", "%E", "%AN%", "APPLE", "a_PLE" })
            {
                yield return new(ILike, "postgresql", null, $"SELECT c.\"id\"{From} WHERE {Name} ILIKE '{pattern}'");
                yield return new(ILike, "postgresql", null, $"SELECT c.\"id\"{From} WHERE {Name} NOT ILIKE '{pattern}'");
            }

            yield return new(ILike, "postgresql", null, $"SELECT c.\"id\", {Name} ILIKE 'a%' AS v{From}");

            const string Items = "BigQuery's items are of ITEM's kind";
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\", {Tags}[OFFSET(0)] AS v{From}");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[OFFSET(0)] = 'a'");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\", {Tags}[OFFSET(1)] AS v{From}", Raises: true);
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\", {Tags}[ORDINAL(1)] AS v{From}");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[ORDINAL(1)] = 'a'");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[ORDINAL(2)] = 'a'", Raises: true);
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\", {Tags}[SAFE_OFFSET(0)] AS v{From}");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[SAFE_OFFSET(0)] = 'a'");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[SAFE_OFFSET(1)] = 'a'", Raises: true);
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\", {Tags}[SAFE_ORDINAL(2)] AS v{From}");
            yield return new(Items, "bigquery", null, $"SELECT c.\"id\"{From} WHERE {Tags}[SAFE_ORDINAL(2)] = 'a'");

            const string Checked = "checked arithmetic is of plain arithmetic's name";
            foreach (var value in new[] { $"{M} + 1", $"{M} - 1", $"{M} * 2", $"-{M}" })
            {
                yield return new(Checked, null, "BIG_QUERY", $"SELECT c.\"id\"{From} WHERE {value} > 1");
                yield return new(Checked, null, "BIG_QUERY", $"SELECT c.\"id\", {value} AS v{From}");
            }

            foreach (var value in new[] { $"{N} + 1", $"{N} - 1", $"{N} * 2", $"-{N}" })
            {
                yield return new(Checked, null, "BIG_QUERY", $"SELECT c.\"id\"{From} WHERE {value} > 1", Raises: true);
                yield return new(Checked, null, "BIG_QUERY", $"SELECT c.\"id\"{From} WHERE {value} = 7", Raises: true);
            }

            const string Remainder = "a remainder is written as the service's %, which no zero divisor fails";
            yield return new(Remainder, null, null, $"SELECT c.\"id\"{From} WHERE MOD({N}, 2) = 1");
            yield return new(Remainder, null, null, $"SELECT c.\"id\"{From} WHERE MOD({N}, 3) < 0");
            yield return new(Remainder, null, null, $"SELECT c.\"id\"{From} WHERE MOD({N}, {M}) = 1", Raises: true);
            yield return new(Remainder, null, null, $"SELECT c.\"id\"{From} WHERE MOD({N}, 0) = 1", Raises: true);
            yield return new(Remainder, null, "LENIENT", $"SELECT c.\"id\"{From} WHERE {N} % 2 = 1");
            yield return new(Remainder, null, "LENIENT", $"SELECT c.\"id\"{From} WHERE {N} % {M} = 1", Raises: true);

            const string Parsing = "StringToArray over a JSON_VALUE parses the text, and is not the path";
            yield return new(Parsing, null, null, $"SELECT c.\"id\"{From} WHERE {Parsed} IS NOT NULL", Stated: ["(\"o1\")", "(\"o2\")"]);
            yield return new(Parsing, null, null, $"SELECT c.\"id\"{From} WHERE {Parsed} IS NULL", Stated: ["(\"o3\")", "(\"o4\")", "(\"o5\")"]);
            yield return new(Parsing, null, null, $"SELECT c.\"id\", {Parsed} AS v{From}", Stated: ["(\"o1\", (\"x\", \"y\"))", "(\"o2\", ())", "(\"o3\", null)", "(\"o4\", null)", "(\"o5\", null)"]);
            yield return new(Parsing, null, null, $"SELECT c.\"id\", CARDINALITY({Parsed}) AS v{From}", Stated: ["(\"o1\", 2)", "(\"o2\", 0)", "(\"o3\", null)", "(\"o4\", null)", "(\"o5\", null)"]);

            const string Windows = "ARRAY_SLICE answers an empty array over a window that does not lie within the array";
            foreach (var window in new[] { "0, 1", "0, 2", "1, 2", "2, 2" })
                yield return new(Windows, "hive", null, $"SELECT c.\"id\", ARRAY_SLICE({Tags}, {window}) AS v{From}");

            const string Guarded = "a CASE the service is sent whole computes an arm only where its condition holds";
            yield return new(Guarded, null, null, $"SELECT c.\"id\", CASE WHEN {M} <> 0 THEN MOD({N}, {M}) END AS v{From}");

            const string Rendered = "a cast of a number to text converts it";
            yield return new(Rendered, null, null, $"SELECT c.\"id\", CAST({N} AS VARCHAR) AS v{From}");
            yield return new(Rendered, null, null, $"SELECT DISTINCT CAST({M} AS VARCHAR) AS v{From}");
            yield return new(Rendered, null, null, $"SELECT MAX(CAST({N} AS VARCHAR)) AS v{From}");
            yield return new(Rendered, null, null, $"SELECT c.\"id\"{From} ORDER BY CAST({N} AS VARCHAR) FETCH FIRST 2 ROWS ONLY");

            const string Aggregates = "the boolean aggregates are of MIN's and MAX's kinds";
            foreach (var (fun, name) in new[] { (null, "EVERY"), (null, "SOME"), ("postgresql", "BOOL_AND"), ("postgresql", "BOOL_OR"), ("bigquery", "LOGICAL_AND"), ("bigquery", "LOGICAL_OR"), ("snowflake", "BOOLAND_AGG"), ((string?)"snowflake", "BOOLOR_AGG") })
            {
                yield return new(Aggregates, fun, null, $"SELECT {name}({B}) AS v{From}");
                yield return new(Aggregates, fun, null, $"SELECT {G} AS g, {name}({B}) AS v{From} GROUP BY {G}");
                yield return new(Aggregates, fun, null, $"SELECT {G} AS g, {name}({W}) AS v{From} GROUP BY {G}");
            }
        }

        static IEnumerable<OperatorStatement> GeographyStatements()
        {
            const string From = " FROM \"places\" AS c";
            const string Shape = "CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_QUERY(c.\"DOC\", '$.g'))";
            const string Parsed = "CLR_ST_GEOG_GEOMFROMGEOJSON(JSON_VALUE(c.\"DOC\", '$.t'))";
            const string Point = "CLR_ST_GEOG_GEOMFROMGEOJSON('{\"type\":\"Point\",\"coordinates\":[40,40]}')";
            const string Near = $"CLR_ST_GEOG_DWITHIN({Shape}, {Point}, 1000)";
            const string Kind = $"CLR_ST_GEOG_GEOMETRYTYPE({Shape})";
            const string Valid = $"CLR_ST_GEOG_ISVALID({Shape})";

            const string Distance = "a distance test is written as a comparison, which the service's NOT binds tighter than";
            foreach (var condition in new[] { Near, $"NOT {Near}", $"{Near} IS FALSE", $"{Near} IS NOT TRUE" })
                yield return new(Distance, null, null, $"SELECT c.\"id\"{From} WHERE {condition}");

            yield return new(Distance, null, null, $"SELECT c.\"id\", CASE WHEN NOT {Near} THEN 1 ELSE 0 END AS v{From}");

            const string Capitals = "Calcite names a type in capitals";
            foreach (var condition in new[] { $"{Kind} = 'POINT'", $"{Kind} = 'Point'", $"{Kind} <> 'POINT'" })
                yield return new(Capitals, null, null, $"SELECT c.\"id\"{From} WHERE {condition}");

            yield return new(Capitals, null, null, $"SELECT c.\"id\", {Kind} AS v{From}");

            const string Judged = "validity is null where no shape is stored";
            foreach (var condition in new[] { Valid, $"NOT {Valid}", $"{Valid} IS FALSE", $"{Valid} IS NULL", $"{Valid} IS NOT TRUE" })
                yield return new(Judged, null, null, $"SELECT c.\"id\"{From} WHERE {condition}");

            yield return new(Judged, null, null, $"SELECT c.\"id\", {Valid} AS v{From}");

            const string Built = "a constructor is null where its text is";
            foreach (var shape in new[] { Shape, Parsed })
            {
                yield return new(Built, null, null, $"SELECT c.\"id\"{From} WHERE {shape} IS NULL");
                yield return new(Built, null, null, $"SELECT c.\"id\"{From} WHERE {shape} IS NOT NULL");
            }

            yield return new(Built, null, null, $"SELECT c.\"id\"{From} WHERE CLR_ST_GEOG_DISTANCE({Parsed}, {Point}) > 1");
            yield return new(Built, null, null, $"SELECT c.\"id\"{From} WHERE CLR_ST_GEOG_ISVALID({Parsed})");

            const string Text = "an accessor over a stored string parses it";
            yield return new(Text, null, null, $"SELECT c.\"id\"{From} WHERE JSON_VALUE(c.\"id\", '$.x') = '1'");
            yield return new(Text, null, null, $"SELECT c.\"id\", JSON_QUERY(c.\"id\", '$') AS v{From} WHERE c.\"id\" = '{{\"x\":1}}'");
        }

        static IEnumerable<OperatorStatement> ReadingStatements()
        {
            const string From = " FROM \"operators\" AS c";

            const string Repeated = "an order is made over a column selected twice";
            foreach (var page in new[] { "", " FETCH FIRST 2 ROWS ONLY", " OFFSET 1 ROWS FETCH NEXT 2 ROWS ONLY" })
            {
                yield return new(Repeated, null, null, $"SELECT c.\"id\" AS a, c.\"id\" AS b{From} ORDER BY a DESC{page}", Ordered: true);
                yield return new(Repeated, null, null, $"SELECT c.\"id\" AS a, c.\"id\" AS b{From} WHERE c.\"id\" <> 'o3' ORDER BY b{page}", Ordered: true);
                yield return new(Repeated, null, null, $"SELECT c.\"id\" AS a, c.\"id\" AS b, INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) AS n{From} ORDER BY a DESC{page}", Ordered: true);
                yield return new(Repeated, null, null, $"SELECT c.\"id\" AS a, INITCAP(c.\"id\") AS n{From} ORDER BY a DESC{page}", Ordered: true);
            }

            const string Root = "a JSON_VALUE at a JSON_QUERY's root is null";
            const string Queried = "JSON_VALUE(JSON_QUERY(c.\"DOC\", '$.v'), '$')";
            yield return new(Root, null, null, $"SELECT c.\"id\", {Queried} AS v{From}");
            yield return new(Root, null, null, $"SELECT c.\"id\"{From} WHERE {Queried} IS NULL");
            yield return new(Root, null, null, $"SELECT c.\"id\"{From} WHERE {Queried} = 'text'");
            yield return new(Root, null, null, $"SELECT c.\"id\"{From} WHERE JSON_VALUE(JSON_QUERY(c.\"DOC\", '$.v'), '$.a') = '7'");

            const string Parsed = "an accessor over an array's element parses its string";
            foreach (var type in new[] { "VARCHAR", "ANY" })
            {
                var each = $"{From}, UNNEST(JSON_QUERY(c.\"DOC\", '$.lines' RETURNING {type} ARRAY)) AS e(v)";
                yield return new(Parsed, null, null, $"SELECT c.\"id\", JSON_VALUE(e.v, '$.a') AS a{each}");
                yield return new(Parsed, null, null, $"SELECT c.\"id\"{each} WHERE JSON_VALUE(e.v, '$.a') IS NOT NULL");
                yield return new(Parsed, null, null, $"SELECT c.\"id\"{each} WHERE JSON_VALUE(e.v, '$.a') IS NULL");
                yield return new(Parsed, null, null, $"SELECT c.\"id\"{each} WHERE JSON_VALUE(e.v, '$') = 'x'");
                yield return new(Parsed, null, null, $"SELECT c.\"id\"{each} WHERE \"IS_DEFINED\"(JSON_VALUE(e.v, '$.a'))");
            }

            const string Boxes = "a VARIANT array's element is held bare, as Calcite's JSON_QUERY holds it";
            const string Elements = " FROM \"operators\" AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.lines' RETURNING VARIANT ARRAY)) AS e(v)";
            yield return new(Boxes, null, null, $"SELECT c.\"id\", JSON_VALUE(e.v, '$.a') AS a{Elements}");
            yield return new(Boxes, null, null, $"SELECT c.\"id\"{Elements} WHERE JSON_VALUE(e.v, '$.a') IS NOT NULL");
            yield return new(Boxes, null, null, $"SELECT c.\"id\"{Elements} WHERE \"IS_DEFINED\"(JSON_VALUE(e.v, '$.a'))");
            yield return new(Boxes, null, null, $"SELECT c.\"id\"{Elements} WHERE UPPER(e.v) = 'X'", Raises: true);

            const string Boxed = "a VARIANT box over a text holds the text";
            const string Value = "CAST(JSON_VALUE(c.\"DOC\", '$.v') AS VARIANT)";
            yield return new(Boxed, null, null, $"SELECT c.\"id\", {Value} AS v{From}");
            yield return new(Boxed, null, null, $"SELECT c.\"id\", CAST({Value} AS VARCHAR) AS v{From}");
            yield return new(Boxed, null, null, $"SELECT c.\"id\", {Value} = CAST('12.5' AS VARIANT) AS v{From}");
            yield return new(Boxed, null, null, $"SELECT c.\"id\", TYPEOF(CAST(c.\"DOC\" AS VARIANT)) AS v{From}");
            yield return new(Boxed, null, null, $"SELECT c.\"id\", CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARIANT) AS v{From}");

            const string Numbered = "a VARIANT box of a number is of the number's type";
            const string M = "JSON_VALUE(c.\"DOC\", '$.m' RETURNING INTEGER)";
            yield return new(Numbered, null, null, $"SELECT c.\"id\", TYPEOF(CAST({M} AS VARIANT)) AS v{From}");
            yield return new(Numbered, null, null, $"SELECT c.\"id\", TYPEOF(CAST(5 AS VARIANT)) AS v{From}");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE CAST({M} + 1 AS VARIANT) = CAST(CAST(4 AS BIGINT) AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE CAST({M} * 2 AS VARIANT) <> CAST(4E0 AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE COALESCE(CAST({M} + 1 AS VARIANT), CAST(0 AS VARIANT)) = CAST(CAST(4 AS BIGINT) AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE COALESCE(CAST({M} + 1 AS VARIANT), CAST(0 AS VARIANT)) <> CAST(CAST(4 AS BIGINT) AS VARIANT)");
            const string Chosen = $"CASE WHEN {M} > 2 THEN {M} ELSE 0 END";
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE CAST(COALESCE({M}, 0) AS VARIANT) = CAST(CAST(4 AS BIGINT) AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE CAST(NULLIF({M}, 0) AS VARIANT) = CAST(CAST(4 AS BIGINT) AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Chosen} AS VARIANT) = CAST(CAST(4 AS BIGINT) AS VARIANT)");
            yield return new(Numbered, null, null, $"SELECT c.\"id\"{From} WHERE COALESCE(CAST({Chosen} AS VARIANT), CAST(0 AS VARIANT)) = CAST(CAST(4 AS BIGINT) AS VARIANT)");

            const string Returned = "a RETURNING ANY is the scalar at the path, and null over an array or an object";
            const string Any = "JSON_VALUE(c.\"DOC\", '$.v' RETURNING ANY)";
            const string Rendered = $"CAST({Any} AS VARCHAR)";
            foreach (var path in new[] { "$.v", "$.lines" })
            {
                var any = $"JSON_VALUE(c.\"DOC\", '{path}' RETURNING ANY)";
                yield return new(Returned, null, null, $"SELECT c.\"id\", CAST({any} AS VARCHAR) AS v{From}");
                yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {any} IS NULL");
                yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {any} IS NOT NULL");
            }

            yield return new(Returned, null, null, $"SELECT c.\"id\", {Any} AS v{From}");
            yield return new(Returned, null, null, $"SELECT DISTINCT {Rendered} AS v{From}");
            yield return new(Returned, null, null, $"SELECT {Rendered} AS v, COUNT(*) AS n{From} GROUP BY {Rendered}");
            yield return new(Returned, null, null, $"SELECT MAX({Rendered}) AS v{From}");
            yield return new(Returned, null, null, $"SELECT c.\"id\", {Any} = 'text' AS v{From}");
            yield return new(Returned, null, null, $"SELECT c.\"id\", {Any} <> 'text' AS v{From}");
            yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {Any} <> 'text'");
            yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {Rendered} = '12.5'");
            yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {Rendered} <> 'text'");
            yield return new(Returned, null, null, $"SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$' RETURNING ANY)['v'] AS v{From}");
            yield return new(Returned, null, null, $"SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.tags' RETURNING ANY)[1] AS v{From}");
            yield return new(Returned, null, null, $"SELECT c.\"id\"{From} WHERE {Any} > 2", Raises: true);

            const string Structured = "a JSON_QUERY typed ANY or VARIANT is null over every scalar";
            foreach (var returning in new[] { "ANY", "VARIANT" })
            {
                string Query(string path) => $"JSON_QUERY(c.\"DOC\", '{path}' RETURNING {returning})";
                yield return new(Structured, null, null, $"SELECT c.\"id\", CAST({Query("$.name")} AS VARCHAR) AS v{From}");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.name")} AS VARCHAR) = 'Apple'");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.name")} AS VARCHAR) IN ('Apple', 'grape')");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE NOT (CAST({Query("$.name")} AS VARCHAR) <> 'Apple')");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.id")} AS VARCHAR) = 'o1'");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.category")} AS VARCHAR) IN ('a', 'b')");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.b")} AS BOOLEAN)");
                yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE CAST({Query("$.b")} AS BOOLEAN) IS NOT NULL");
            }

            const string QueriedAny = "JSON_QUERY(c.\"DOC\", '$.v' RETURNING ANY)";
            yield return new(Structured, null, null, $"SELECT c.\"id\"{From} WHERE JSON_QUERY(c.\"DOC\", '$.n' RETURNING ANY) > 2");
            yield return new(Structured, null, null, $"SELECT c.\"id\", CAST({QueriedAny} AS VARCHAR) AS v{From}");
            yield return new(Structured, null, null, $"SELECT c.\"id\", UPPER(CAST({QueriedAny} AS VARCHAR)) AS v{From}");
            yield return new(Structured, null, null, $"SELECT CAST({QueriedAny} AS VARCHAR) AS v, COUNT(*) AS n{From} GROUP BY CAST({QueriedAny} AS VARCHAR)");

            const string Coalesced = "a COALESCE's arm compares the text a rendering holds";
            const string Text = "COALESCE(JSON_VALUE(c.\"DOC\", '$.v'), '')";
            foreach (var condition in new[] { $"{Text} LIKE '12%'", $"{Text} LIKE '%.5'", $"{Text} NOT LIKE 'te%'", $"{Text} = '12.5'", "COALESCE(JSON_QUERY(c.\"DOC\", '$.v'), '') = '[1]'" })
                yield return new(Coalesced, null, null, $"SELECT c.\"id\"{From} WHERE {condition}");

            const string Scaled = "a DECIMAL keeps the trailing zeros of its scale";
            yield return new(Scaled, null, null, $"SELECT q.i, CAST(q.w AS VARCHAR) AS v FROM (SELECT c.\"id\" AS i, 7.50 AS w{From} ORDER BY c.\"id\" FETCH FIRST 3 ROWS ONLY) AS q");

            const string Tested = "a type test kept in process reads the document";
            yield return new(Tested, null, null, $"SELECT c.\"id\", \"IS_OBJECT\"(JSON_QUERY(c.\"DOC\", '$.v')) AS v{From}");
            yield return new(Tested, null, null, $"SELECT c.\"id\", INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) || CAST(\"IS_DEFINED\"(JSON_QUERY(c.\"DOC\", '$.v')) AS VARCHAR) AS v{From}");
            yield return new(Tested, null, null, $"SELECT JSON_VALUE(c.\"DOC\", '$.g') AS g{From} WHERE INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Grape' OR \"IS_NUMBER\"(JSON_VALUE(c.\"DOC\", '$.v'))");

            const string Named = "a member named with a character ISO-8859-1 cannot hold is read at its path";
            foreach (var at in new[] { ".\\540D", "[''\\540D'']" })
            {
                var number = $"JSON_VALUE(c.\"DOC\", U&'$.k{at}' RETURNING INTEGER)";
                var text = $"JSON_VALUE(c.\"DOC\", U&'$.t{at}')";
                yield return new(Named, null, null, $"SELECT c.\"id\"{From} WHERE MOD({number}, 2) = 1");
                yield return new(Named, null, "LENIENT", $"SELECT c.\"id\"{From} WHERE {number} % 2 = 1");
                yield return new(Named, null, null, $"SELECT c.\"id\"{From} WHERE {number} + 1 = 8");
                yield return new(Named, null, null, $"SELECT c.\"id\"{From} WHERE UPPER({text}) = 'AB'");
                yield return new(Named, null, null, $"SELECT c.\"id\"{From} WHERE {text} < 'b'");
            }

            const string Unsendable = "a name holding a lone surrogate is read in process, since no statement can send it";
            const string Lone = "JSON_VALUE(c.\"DOC\", U&'$.t[''a\\D800b'']')";
            yield return new(Unsendable, null, null, $"SELECT c.\"id\"{From} WHERE {Lone} = 'ab'");
            yield return new(Unsendable, null, null, $"SELECT c.\"id\"{From} WHERE {Lone} IS NULL");
            yield return new(Unsendable, null, null, $"SELECT c.\"id\", {Lone} AS v{From}");
            yield return new(Unsendable, null, null, $"SELECT c.\"id\"{From} WHERE JSON_QUERY(c.\"DOC\", '$.t' RETURNING ANY)[U&'a\\D800b'] IS NOT NULL");
            yield return new(Unsendable, null, null, $"SELECT c.\"id\" AS U&\"a\\D800b\"{From}");
        }

        /// <summary>
        /// Opens a connection naming a statement's libraries and conformance, over a root schema holding
        /// <paramref name="table"/> as <paramref name="name"/>, the functions the adapter offers a schema and the geography package's.
        /// </summary>
        static CalciteDataSource OperatorsSource(string? fun, string? conformance, string name, Table table)
        {
            var settings = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            };
            if (fun is not null)
                settings.Fun = fun;
            if (conformance is not null)
                settings.Conformance = conformance;

            return new CalciteDataSourceBuilder(settings.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add(name, table);
                    for (var entries = Adapter.Sql.CosmosSchemaFunctions.Instance.entries().iterator(); entries.hasNext();)
                    {
                        var entry = (java.util.Map.Entry)entries.next();
                        root.add((string)entry.getKey(), (Function)entry.getValue());
                    }

                    Apache.Calcite.Geography.Schema.GeographySchema.AddTo(root);
                })
                .Build();
        }

        /// <summary>Runs a statement through a connection of its own and keeps a failure as its answer.</summary>
        static async Task<Outcome> AttemptThroughAConnection(OperatorStatement statement, string sql, string name, Table table)
        {
            try
            {
                using var source = OperatorsSource(statement.Fun, statement.Conformance, name, table);
                using var connection = source.OpenConnection();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = await command.ExecuteReaderAsync();
                var rows = new List<string>();
                while (await reader.ReadAsync())
                    rows.Add(Canonical(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i)).ToArray()));

                return new Outcome(rows, null);
            }
            catch (Exception e)
            {
                return new Outcome(null, e);
            }
        }

        /// <summary>The innermost failure of an outcome, its type and the first line of what it says; none where it answered.</summary>
        static string? Failure(Outcome outcome)
        {
            var failure = outcome.Raised;
            while (failure?.InnerException is { } inner)
                failure = inner;

            return failure is null ? null : failure.GetType().Name + ": " + failure.Message.Split('\n')[0].TrimEnd('\r');
        }

        /// <summary>
        /// An operator that shares its name or its kind with one the adapter writes answers as itself: each statement, run
        /// through a connection naming the library or the conformance its operator comes from, over a container that types
        /// what it reads, answers the rows Calcite answers for it over the same documents held in process, with no adapter,
        /// and fails where Calcite fails. <c>ILIKE</c> and <c>NOT ILIKE</c> ignore a letter's case, where <c>LIKE</c> does
        /// not; BigQuery's items count from the base each names; arithmetic under a conformance that checks it raises where
        /// the plain operator wraps; a remainder raises at a zero divisor, where the service's <c>%</c> answers; and a
        /// boolean aggregate leaves out a null, where the service's <c>MIN</c> takes it for the least value. <c>StringToArray</c> has no
        /// body in Calcite, so its rows are stated: the array of a text that holds one, and null over any other. An array's
        /// window that does not lie within it is empty, and a number read as one is converted to the text a cast asks.
        /// </summary>
        /// <remarks>
        /// These are outside the corpus, which plans through no connection, and a Calcite error refines to anything in
        /// <see cref="Refines"/>, so what each side raises is asked here itself. Whether Calcite answers or fails is stated
        /// beside each statement, so that one whose reading fails for another reason compares nothing unseen.
        /// </remarks>
        [Fact]
        public async Task AnOperatorOfASharedNameOrKindAnswersAsItself() => await EachAnswersAsCalcite(Operators, OperatorsDocuments, OperatorStatements());

        /// <summary>
        /// A geography stored as GeoJSON answers as Calcite answers over the same documents: a distance test negated, read
        /// as false and beneath a choice; a type in capitals; a validity null, not false, where no shape is stored; a
        /// constructor null over a scalar, an absent path and a null alike; and one over <c>JSON_VALUE</c>, which reads the
        /// text a string holds and is null over the object a path holds.
        /// </summary>
        [Fact]
        public async Task AStoredGeographyAnswersAsCalcites() => await EachAnswersAsCalcite(Places, PlacesDocuments, GeographyStatements());

        /// <summary>
        /// What a connection's plan reads answers as Calcite answers over the same documents: an order over a column selected
        /// twice, whole and a page at a time, an accessor over the text of a query or an array's element, a text in a box and a
        /// number in one, compared as well, in a <c>COALESCE</c>'s arm among them, a rendering compared there, a
        /// <c>RETURNING ANY</c> selected, cast, grouped, tested, compared and subscripted, a <c>JSON_QUERY</c> typed <c>ANY</c>
        /// or <c>VARIANT</c> cast to text and to a boolean and compared, at the id and the partition key too, a decimal at its scale, a type
        /// test, a member named <c>名</c> through a remainder, a sum, <c>UPPER</c> and an ordering, a member and a column named
        /// with a lone surrogate, and an accessor and <c>UPPER</c> over an element of a <c>VARIANT</c> array.
        /// </summary>
        [Fact]
        public async Task AReadingThroughAConnectionAnswersAsCalcites() => await EachAnswersAsCalcite(Operators, OperatorsDocuments, ReadingStatements());

        static async Task EachAnswersAsCalcite(CosmosContainerMetadata asked, string[] stored, IEnumerable<OperatorStatement> statements)
        {
            if (_client is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var (metadata, container) = (await OperatorsContainers.Value).Single(c => c.Metadata.Name == asked.Name);
            var documents = new MaterialisedTable([("id", SqlTypeName.VARCHAR)], [.. stored.Select(d =>
            {
                using var document = System.Text.Json.JsonDocument.Parse(d);
                return (d, new string?[] { document.RootElement.GetProperty("id").GetRawText() });
            })]);

            var wrong = new List<string>();
            foreach (var statement in statements)
            {
                var oracle = statement.Stated is { } stated
                    ? new Outcome([.. stated], null)
                    : await AttemptThroughAConnection(statement, statement.Sql.Replace($"\"{asked.Name}\"", "(SELECT \"id\", \"d\" AS \"DOC\" FROM \"documents\")"), "documents", documents);
                if (oracle.Raised is not null != statement.Raises)
                {
                    wrong.Add($"{statement.Shared}: {statement.Sql}\n  Calcite {(oracle.Raised is null ? "answered [" + string.Join("; ", oracle.Rows!) + "]" : "failed: " + oracle.Raised)}, which the statement does not state");
                    continue;
                }

                var sent = new List<string>();
                var pushed = await AttemptThroughAConnection(statement, statement.Sql, metadata.Name,
                    new CosmosTable(TestReasoning.Bind(metadata).WithServiceTarget(CosmosEmulator.ServiceTarget), Recorded(new CosmosQueryExecutor(container), sent)));

                var difference = statement.Raises
                    ? Failure(pushed) == Failure(oracle) ? null : $"{statement.Sql}\n  pushed: {Failure(pushed) ?? "[" + string.Join("; ", pushed.Rows!) + "]"} where Calcite fails: {Failure(oracle)}"
                    : statement.Fails is { } fails
                        ? Failure(pushed) == fails ? null : $"{statement.Sql}\n  pushed: {Failure(pushed) ?? "[" + string.Join("; ", pushed.Rows!) + "]"} where it is known to fail: {fails}"
                        : Refines(statement.Sql, statement.Ordered, oracle, pushed);
                TestContext.Current.TestOutputHelper?.WriteLine($"{(difference is null ? "alike" : "APART")}{(statement.Raises ? ", Calcite failing: " + Failure(oracle) : "")}{(statement.Fails is null ? "" : ", known to fail")}: {statement.Sql}\n  sent: {string.Join(" || ", sent)}");
                if (sent.Count == 0)
                    wrong.Add($"{statement.Shared}: {statement.Sql}\n  reached no service, so this asks nothing: {pushed.Raised}");
                else if (difference is not null)
                    wrong.Add($"{statement.Shared}: {difference}\n  sent: {string.Join(" || ", sent)}");
            }

            wrong.Should().BeEmpty(string.Join("\n", wrong));
        }

    }

}
