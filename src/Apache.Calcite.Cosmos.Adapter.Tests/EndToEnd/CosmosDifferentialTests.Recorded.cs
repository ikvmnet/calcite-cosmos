using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.sql.type;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    public partial class CosmosDifferentialTests
    {

        // ── Readings TODO.md records as open, until the pull request that reads each ────────────────────────────────────

        /// <summary>
        /// The containers the recorded readings are asked over. Undeclared: one whose documents mix what each reading meets,
        /// an array and an object at <c>a</c> and <c>m</c>, elements of every kind in <c>l</c>, and at <c>o.n</c> and
        /// <c>v</c> an object, a string, a number and an array; one whose elements are numbers, and one whose elements are
        /// texts that spell a number. Declared: one whose <c>a</c> is an object, <c>m</c> an array, <c>o.n</c> a string and
        /// <c>v</c> an array; one whose elements are strings; and one whose elements are numbers.
        /// </summary>
        static readonly (CosmosContainerMetadata Metadata, string[] Documents)[] RecordedTables =
        [
            (new CosmosContainerMetadata("recorded_mixed", ["/category"]),
            [
                """{ "id": "x0", "category": "b", "a": ["x", "y"], "m": { "n": "5" }, "l": ["5"], "o": { "n": { "x": 1 } }, "v": { "x": 1 } }""",
                """{ "id": "x1", "category": "a", "a": ["z"], "m": {}, "l": [5], "o": { "n": "5" }, "v": [1, 2] }""",
                """{ "id": "x2", "category": "b", "a": { "x": 1 }, "m": [1], "l": ["x"], "o": { "n": 5 }, "v": "s" }""",
                """{ "id": "x3", "category": "a", "a": [], "m": { "n": "a" }, "l": [2.5], "o": { "n": [1] }, "v": {} }""",
                """{ "id": "x4", "category": "b", "l": [true] }""",
                """{ "id": "x5", "category": "a", "a": "s", "m": 5, "l": [], "o": {}, "v": null }""",
            ]),
            (new CosmosContainerMetadata("recorded_numbers", ["/category"]),
            [
                """{ "id": "n0", "category": "b", "l": [0.1] }""",
                """{ "id": "n1", "category": "a", "l": [5] }""",
                """{ "id": "n2", "category": "b", "l": [2.5] }""",
                """{ "id": "n3", "category": "a", "l": [null] }""",
                """{ "id": "n4", "category": "b", "l": [] }""",
            ]),
            (new CosmosContainerMetadata("recorded_texts", ["/category"]),
            [
                """{ "id": "t0", "category": "b", "l": ["5"] }""",
                """{ "id": "t1", "category": "a", "l": [" 5"] }""",
                """{ "id": "t2", "category": "b", "l": ["5.0"] }""",
                """{ "id": "t3", "category": "a", "l": [5] }""",
                """{ "id": "t4", "category": "b", "l": [null] }""",
            ]),
            (new CosmosContainerMetadata("recorded_structures", ["/category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                { "type": "object", "required": ["a", "m", "o", "v"], "properties": {
                  "a": { "type": "object" }, "m": { "type": "array" }, "v": { "type": "array" },
                  "o": { "type": "object", "required": ["n"], "properties": { "n": { "type": "string" } } } } }
                """)!)),
            [
                """{ "id": "s0", "category": "b", "a": { "x": 1 }, "m": [1, 2], "o": { "n": "5" }, "v": [1, 2] }""",
                """{ "id": "s1", "category": "a", "a": {}, "m": [], "o": { "n": "abc" }, "v": [] }""",
            ]),
            (new CosmosContainerMetadata("recorded_strings", ["/category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                { "type": "object", "required": ["l"], "properties": { "l": { "type": "array", "items": { "type": "string" } } } }
                """)!)),
            [
                """{ "id": "w0", "category": "b", "l": ["x"] }""",
                """{ "id": "w1", "category": "a", "l": ["5"] }""",
                """{ "id": "w2", "category": "b", "l": ["abc", "y"] }""",
            ]),
            (new CosmosContainerMetadata("recorded_counts", ["/category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""
                { "type": "object", "required": ["l"], "properties": { "l": { "type": "array", "items": { "type": "number" } } } }
                """)!)),
            [
                """{ "id": "k0", "category": "b", "l": [5] }""",
                """{ "id": "k1", "category": "a", "l": [2.5] }""",
                """{ "id": "k2", "category": "b", "l": [0, -5] }""",
            ]),
        ];

        static readonly Lazy<Task<IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>>> RecordedContainers = new(() => SeededOnce(async (database, token) =>
        {
            var seeded = new List<(CosmosContainerMetadata Metadata, Container Container)>();
            foreach (var (metadata, documents) in RecordedTables)
                seeded.Add((metadata, await Seed(database, metadata.Name, documents, token)));

            return seeded;
        }));

        /// <summary>How a recorded reading parts from Calcite.</summary>
        enum Parting
        {

            /// <summary>
            /// Calcite fails over some of the documents the container's declaration admits, and the adapter answers, which
            /// refines the failure (DESIGN.md, <i>Differential testing</i>); the reading that fixes the class leaves the
            /// statement to Calcite where nothing proves the path, and it fails there as Calcite fails.
            /// </summary>
            Refines,

            /// <summary>Calcite answers, and the adapter answers otherwise.</summary>
            Wrong,

            /// <summary>
            /// Calcite fails over every document the container's declaration admits, and the adapter answers, where a
            /// statement Calcite fails over every document must fail as Calcite fails it (DESIGN.md, <i>Vacuity is a
            /// table</i>).
            /// </summary>
            Vacuous,

        }

        /// <summary>A reading <c>TODO.md</c> records as open: the class it belongs to, how it parts from Calcite, and the statement.</summary>
        /// <param name="Class">The class, as <c>TODO.md</c> names it.</param>
        /// <param name="Kind">How it parts from Calcite.</param>
        /// <param name="Sql">The statement, over one of <see cref="RecordedTables"/> as <c>c</c>.</param>
        /// <param name="Conformance">The conformance the connection names, or none.</param>
        sealed record RecordedReading(string Class, Parting Kind, string Sql, string? Conformance = null);

        static IEnumerable<RecordedReading> RecordedReadings()
        {
            const string Collection = "a JSON_QUERY returning an array or a map";
            const string Element = "an element of an ANY or VARIANT array";
            const string Item = "an item of a JSON_QUERY typed ANY";
            const string Array = "JSON_QUERY(c.\"DOC\", '$.a' RETURNING VARCHAR ARRAY)";
            const string Map = "JSON_QUERY(c.\"DOC\", '$.m' RETURNING MAP<VARCHAR, VARCHAR>)";
            const string Member = "JSON_QUERY(c.\"DOC\", '$.o' RETURNING ANY)['n']['x']";
            const string Named = "JSON_QUERY(c.\"DOC\", '$.v' RETURNING ANY)['x']";
            static string Where(string table, string condition) => $"SELECT c.\"id\" FROM \"{table}\" AS c WHERE {condition}";
            static string Elements(string table, string path, string type, string condition) => $"SELECT c.\"id\" FROM \"{table}\" AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.{path}' RETURNING {type} ARRAY)) AS e(v) WHERE {condition}";

            // A JSON_QUERY returning an array or a map is read as the path: its null test as the path's kind, CARDINALITY as
            // the service's, a selected column as the array where the path holds one, a traversal as the path's. Calcite
            // casts the structure Java's reader built, and fails over an object for an array and over an array for a map.
            yield return new(Collection, Parting.Refines, Where("recorded_mixed", $"{Array} IS NOT NULL"));
            yield return new(Collection, Parting.Refines, Where("recorded_mixed", $"CARDINALITY({Array}) = 2"));
            yield return new(Collection, Parting.Refines, $"SELECT c.\"id\", CARDINALITY({Array}) AS n FROM \"recorded_mixed\" AS c");
            yield return new(Collection, Parting.Refines, $"SELECT c.\"id\", {Array} AS a FROM \"recorded_mixed\" AS c");
            yield return new(Collection, Parting.Refines, Where("recorded_mixed", $"{Map} IS NOT NULL"));
            yield return new(Collection, Parting.Refines, Elements("recorded_mixed", "a", "ANY", "e.v IS NOT NULL"));
            yield return new(Collection, Parting.Vacuous, Where("recorded_structures", $"{Array} IS NOT NULL"));
            yield return new(Collection, Parting.Vacuous, Where("recorded_structures", $"{Array} IS NULL"));
            yield return new(Collection, Parting.Vacuous, Where("recorded_structures", $"CARDINALITY({Array}) = 2"));
            yield return new(Collection, Parting.Vacuous, $"SELECT c.\"id\", {Array} AS a FROM \"recorded_structures\" AS c");
            yield return new(Collection, Parting.Vacuous, Where("recorded_structures", $"{Map} IS NOT NULL"));
            yield return new(Collection, Parting.Vacuous, Elements("recorded_structures", "a", "ANY", "e.v IS NOT NULL"));

            // An element of an ANY or a VARIANT array is bound to no reading, so the older writer writes a condition over it
            // whole. Calcite compares an ANY with a decimal exactly, reads numeric text in its numeric functions, and fails
            // ordering or adding across kinds, LIKE over a number and a unary minus over any element; it holds a VARIANT
            // element in no box, so it equals no text and fails a cast, LIKE and UPPER over every one.
            yield return new(Element, Parting.Refines, Elements("recorded_mixed", "l", "ANY", "e.v > 2"));
            yield return new(Element, Parting.Refines, Elements("recorded_mixed", "l", "ANY", "e.v LIKE 'x%'"));
            yield return new(Element, Parting.Refines, Elements("recorded_mixed", "l", "ANY", "e.v + 1 = 6"));
            yield return new(Element, Parting.Refines, Elements("recorded_mixed", "l", "VARIANT", "CAST(e.v AS VARCHAR) = 'x'"));
            yield return new(Element, Parting.Wrong, Elements("recorded_numbers", "l", "ANY", "e.v = 0.1"));
            yield return new(Element, Parting.Wrong, Elements("recorded_numbers", "l", "ANY", "e.v IN (0.1, 0.5)"));
            yield return new(Element, Parting.Wrong, Elements("recorded_numbers", "l", "ANY", "NOT (e.v = 0.1)"));
            yield return new(Element, Parting.Wrong, Elements("recorded_numbers", "l", "ANY", "e.v > 0.1"));
            yield return new(Element, Parting.Wrong, Elements("recorded_numbers", "l", "ANY", "e.v + 0.1 = 0.2"));
            yield return new(Element, Parting.Wrong, Elements("recorded_texts", "l", "ANY", "MOD(e.v, 2) = 1"));
            yield return new(Element, Parting.Wrong, Elements("recorded_texts", "l", "ANY", "POWER(e.v, 2) = 25"));
            yield return new(Element, Parting.Wrong, Elements("recorded_texts", "l", "ANY", "e.v % 2 = 1"), "LENIENT");
            yield return new(Element, Parting.Wrong, Elements("recorded_texts", "l", "VARIANT", "e.v = '5'"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "ANY", "e.v > 2"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "ANY", "e.v + 1 = 6"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "ANY", "e.v BETWEEN 0.1 AND 0.2"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "VARIANT", "CAST(e.v AS VARCHAR) = 'x'"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "VARIANT", "UPPER(e.v) = 'X'"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_strings", "l", "VARIANT", "e.v LIKE 'x%'"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_counts", "l", "ANY", "e.v LIKE 'x%'"));
            yield return new(Element, Parting.Vacuous, Elements("recorded_counts", "l", "ANY", "-e.v = -5"));

            // An item of a JSON_QUERY typed ANY is read as the member's path. Calcite's item by name fails over a member
            // that is a scalar or an array, and by index over one that is not an array.
            yield return new(Item, Parting.Refines, Where("recorded_mixed", $"{Member} IS NOT NULL"));
            yield return new(Item, Parting.Refines, Where("recorded_mixed", $"{Member} = 1"));
            yield return new(Item, Parting.Refines, Where("recorded_mixed", $"{Named} IS NOT NULL"));
            yield return new(Item, Parting.Refines, "SELECT c.\"id\", (JSON_QUERY(c.\"DOC\", '$.o' RETURNING ANY)['n'][1] IS NULL) AS n FROM \"recorded_mixed\" AS c");
            yield return new(Item, Parting.Refines, "SELECT q.x FROM (SELECT DISTINCT JSON_QUERY(c.\"DOC\", '$.o' RETURNING ANY)['n'] AS x FROM \"recorded_mixed\" AS c) AS q WHERE q.x['x'] IS NOT NULL");
            yield return new(Item, Parting.Vacuous, Where("recorded_structures", $"{Member} IS NOT NULL"));
            yield return new(Item, Parting.Vacuous, Where("recorded_structures", $"{Member} = 5"));
            yield return new(Item, Parting.Vacuous, Where("recorded_structures", $"{Named} IS NULL"));
        }

        /// <summary>
        /// Every reading <c>TODO.md</c> records as open still parts from Calcite as it is recorded, over documents the
        /// service holds: a <c>JSON_QUERY</c> returning an array or a map, an element of an <c>ANY</c> or <c>VARIANT</c>
        /// array, and an item of a <c>JSON_QUERY</c> typed <c>ANY</c>, each read as the path. One that answers where Calcite
        /// fails over some documents is held to answering and to Calcite's answering over another alone, one that answers
        /// where Calcite fails over every document to answering and to Calcite's failing over each alone, and one that
        /// answers otherwise to answering otherwise, so that the pull request that reads the class moves each into the
        /// differential its reading adds.
        /// </summary>
        /// <remarks>
        /// <see cref="Divergences"/> cannot hold them, since <see cref="Refines"/> takes any answer where Calcite fails.
        /// Calcite reads the documents as the service returns them.
        /// </remarks>
        [Fact]
        public async Task EveryRecordedReadingStillPartsFromCalcite()
        {
            if (_client is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            static MaterialisedTable Held(IEnumerable<string> documents) => new([("id", SqlTypeName.VARCHAR)], [.. documents.Select(d =>
            {
                using var document = System.Text.Json.JsonDocument.Parse(d);
                return (d, new string?[] { document.RootElement.GetProperty("id").GetRawText() });
            })]);

            var containers = new Dictionary<string, (CosmosContainerMetadata Metadata, Container Container, List<string> Stored)>();
            foreach (var (metadata, container) in await RecordedContainers.Value)
            {
                var stored = new List<string>();
                using (var iterator = container.GetItemQueryStreamIterator("SELECT VALUE c FROM c"))
                    while (iterator.HasMoreResults)
                    {
                        using var page = await iterator.ReadNextAsync(TestContext.Current.CancellationToken);
                        page.EnsureSuccessStatusCode();
                        using var parsed = System.Text.Json.JsonDocument.Parse(page.Content);
                        stored.AddRange(parsed.RootElement.GetProperty("Documents").EnumerateArray().Select(d => d.GetRawText()));
                    }

                stored.Should().HaveCount(RecordedTables.Single(t => t.Metadata.Name == metadata.Name).Documents.Length, metadata.Name + " holds what was seeded");
                containers[metadata.Name] = (metadata, container, stored);
            }

            var closed = new List<string>();
            foreach (var reading in RecordedReadings())
            {
                var name = reading.Sql.Split("FROM \"")[1].Split('"')[0];
                var (metadata, container, stored) = containers[name];
                var statement = new OperatorStatement(reading.Class, null, reading.Conformance, reading.Sql);
                var inProcess = reading.Sql.Replace($"\"{name}\"", "(SELECT \"id\", \"d\" AS \"DOC\" FROM \"documents\")");
                var oracle = await AttemptThroughAConnection(statement, inProcess, "documents", Held(stored));

                // The kind is Calcite's over each document alone: one failing over every document fails over each, and one
                // failing over some answers over another.
                var answersAlone = new List<string>();
                foreach (var document in stored)
                    if ((await AttemptThroughAConnection(statement, inProcess, "documents", Held([document]))).Raised is null)
                    {
                        using var parsed = System.Text.Json.JsonDocument.Parse(document);
                        answersAlone.Add(parsed.RootElement.GetProperty("id").GetString()!);
                    }

                var sent = new List<string>();
                var pushed = await AttemptThroughAConnection(statement, reading.Sql, name,
                    new CosmosTable(TestReasoning.Bind(metadata).WithServiceTarget(CosmosEmulator.ServiceTarget), Recorded(new CosmosQueryExecutor(container), sent)));

                static List<string>? Rows(Outcome outcome) => outcome.Rows is null ? null : [.. outcome.Rows.Order(StringComparer.Ordinal)];
                var (expected, answered) = (Rows(oracle), Rows(pushed));
                var verdict = reading.Kind switch
                {
                    Parting.Wrong when expected is null => "Calcite fails: " + Failure(oracle),
                    Parting.Wrong when answered is not null && answered.SequenceEqual(expected) => "answers as Calcite does",
                    Parting.Wrong => null,
                    _ when expected is not null => "Calcite answers: [" + string.Join("; ", expected) + "]",
                    Parting.Refines when answersAlone.Count == 0 => "Calcite fails over every document alone",
                    Parting.Vacuous when answersAlone.Count > 0 => "Calcite answers over " + string.Join(", ", answersAlone) + " alone",
                    _ when answered is null => "fails where Calcite fails: " + Failure(pushed),
                    _ => null,
                };
                TestContext.Current.TestOutputHelper?.WriteLine($"{verdict ?? "parts as recorded"}, {reading.Kind}: {reading.Sql}\n  pushed: {Failure(pushed) ?? "[" + string.Join("; ", answered!) + "]"}\n  sent: {string.Join(" || ", sent)}");
                if (verdict is not null)
                    closed.Add($"{reading.Class}, recorded as {reading.Kind}: {reading.Sql}\n  {verdict}\n  sent: {string.Join(" || ", sent)}");
            }

            // Agreement is the good outcome and still a failure here, because the record is now wrong: move the statement
            // into the differential of the reading that closed it, and delete its entry.
            closed.Should().BeEmpty("a reading recorded as open that no longer parts as recorded belongs with the reading that fixed it:\n" + string.Join("\n", closed));
        }

    }

}
