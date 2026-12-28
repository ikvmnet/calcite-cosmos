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

        // ── A statement's own SQL/JSON accessors ────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// What each document holds at <c>v</c>, at <c>o.n</c>, at <c>o.p.q</c> and first in <c>a</c>, by class:
        /// strings, one spelling a number, one a boolean and one a date, and the empty one; numbers, a fraction and one
        /// past an <c>INTEGER</c> among them; a negative zero; both booleans; a JSON null; nothing, where <c>o</c> and
        /// <c>a</c> are empty; two objects; two arrays; and strings spelling an object's and an array's JSON and the
        /// text Java writes of a map and a list.
        /// </summary>
        static readonly (string Class, string[] Values)[] AccessorClasses =
        [
            ("str", ["\"abc\"", "\"5\"", "\"\"", "\"true\"", "\"2020-01-01\""]),
            ("num", ["5", "2.5", "0", "-7", "2147483648"]),
            ("negz", ["-0.0"]),
            ("bool", ["true", "false"]),
            ("null", ["null"]),
            ("absent", [""]),
            ("obj", ["{\"x\": 1}", "{}"]),
            ("arr", ["[1, 2]", "[]"]),
            ("jstr", ["\"{\\\"x\\\":1}\"", "\"[1,2]\"", "\"{x=1}\"", "\"[1, 2]\"", "\"abcd\""]),
        ];

        /// <summary>
        /// A document for each value of a class of <see cref="AccessorClasses"/>, named by its class and its place
        /// there, or of every class.
        /// </summary>
        static string[] AccessorsDocuments(string kind) => [.. AccessorClasses.Where(c => kind == "all" || c.Class == kind).SelectMany(c => c.Values.Select((v, i) => v.Length == 0
            ? $$"""{ "id": "{{c.Class}}{{i}}", "category": "{{(i % 2 == 0 ? "abc" : "zz")}}", "o": { "p": {} }, "a": [] }"""
            : $$"""{ "id": "{{c.Class}}{{i}}", "category": "{{(i % 2 == 0 ? "abc" : "zz")}}", "v": {{v}}, "o": { "n": {{v}}, "p": { "q": {{v}} } }, "a": [{{v}}, "x"] }"""))];

        /// <summary>
        /// A container holding every class, and one for each class alone: a restriction to a class's ids in the
        /// statement would be sent, and the rest computed over the documents it fetches, where Calcite computes it over
        /// every one.
        /// </summary>
        static readonly Lazy<Task<IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>>> AccessorsContainers = new(() => SeededOnce(async (database, token) =>
        {
            var seeded = new List<(CosmosContainerMetadata Metadata, Container Container)>();
            foreach (var kind in AccessorClasses.Select(c => c.Class).Prepend("all"))
            {
                var table = new CosmosContainerMetadata(AccessorsTableOf(kind), ["/category"]);
                seeded.Add((table, await Seed(database, table.Name, AccessorsDocuments(kind), token)));
            }

            return seeded;
        }));

        /// <summary>The container of a class's documents, or of every class's.</summary>
        static string AccessorsTableOf(string kind) => kind == "all" ? "accessors" : "accessors_" + kind;

        /// <summary>
        /// The cells asked, each <c>accessor:RETURNING|form|cast|position|class</c>: every cell a hunt over the whole
        /// matrix found answering otherwise than Calcite, or answering where Calcite raises, and beside them cells that
        /// hold each accessor, each <c>RETURNING</c>, form, cast, position and class at least once.
        /// </summary>
        /// <remarks>
        /// The matrix is <c>JSON_VALUE</c> and <c>JSON_QUERY</c> under no <c>RETURNING</c>, <c>ANY</c>, <c>VARIANT</c>
        /// and each scalar type; the accessor itself, an item of it, an element, a nested item, a member path, and the
        /// id's, the partition key's and a member's items through the root; each bare and cast to each SQL type;
        /// compared by <c>=</c>, <c>&lt;&gt;</c> and <c>IN</c>, ordered against a value of its type and against a
        /// number, tested for null both ways and by <c>IS TRUE</c>, matched and under <c>OR</c>, selected, grouped on,
        /// ordered by and joined on; over a container holding every class, and over each class alone.
        /// </remarks>
        static readonly string[] AccessorCells =
        [
            "JQ:BOOLEAN|member|BOOLEAN|c-isn|all",
            "JQ:BOOLEAN|member|BOOLEAN|c-nn|all",
            "JQ:BOOLEAN|member|VARCHAR|c-isn|all",
            "JQ:BOOLEAN|member|VARCHAR|c-nn|all",
            "JQ:BOOLEAN|member|VARIANT|c-isn|all",
            "JQ:BOOLEAN|member|VARIANT|c-nn|all",
            "JQ:BOOLEAN|member|bare|c-isn|all",
            "JQ:BOOLEAN|member|bare|c-nn|all",
            "JQ:BOOLEAN|self|BOOLEAN|c-isn|all",
            "JQ:BOOLEAN|self|BOOLEAN|c-nn|all",
            "JQ:BOOLEAN|self|VARCHAR|c-isn|all",
            "JQ:BOOLEAN|self|VARCHAR|c-nn|all",
            "JQ:BOOLEAN|self|VARIANT|c-isn|all",
            "JQ:BOOLEAN|self|VARIANT|c-nn|all",
            "JQ:BOOLEAN|self|bare|c-isn|all",
            "JQ:BOOLEAN|self|bare|c-nn|all",
            "JQ:DATE|member|DATE|c-isn|all",
            "JQ:DATE|member|DATE|c-nn|all",
            "JQ:DATE|member|VARCHAR|c-isn|all",
            "JQ:DATE|member|VARCHAR|c-nn|all",
            "JQ:DATE|member|bare|c-isn|all",
            "JQ:DATE|member|bare|c-nn|all",
            "JQ:DATE|self|DATE|c-isn|all",
            "JQ:DATE|self|DATE|c-nn|all",
            "JQ:DATE|self|VARCHAR|c-isn|all",
            "JQ:DATE|self|VARCHAR|c-nn|all",
            "JQ:DATE|self|bare|c-isn|all",
            "JQ:DATE|self|bare|c-nn|all",
            "JQ:DOUBLE|member|DOUBLE|c-isn|all",
            "JQ:DOUBLE|member|DOUBLE|c-ne|all",
            "JQ:DOUBLE|member|DOUBLE|c-nn|all",
            "JQ:DOUBLE|member|VARCHAR|c-isn|all",
            "JQ:DOUBLE|member|VARCHAR|c-nn|all",
            "JQ:DOUBLE|member|VARIANT|c-isn|all",
            "JQ:DOUBLE|member|VARIANT|c-nn|all",
            "JQ:DOUBLE|member|bare|c-isn|all",
            "JQ:DOUBLE|member|bare|c-ne|all",
            "JQ:DOUBLE|member|bare|c-nn|all",
            "JQ:DOUBLE|self|DOUBLE|c-isn|all",
            "JQ:DOUBLE|self|DOUBLE|c-ne|all",
            "JQ:DOUBLE|self|DOUBLE|c-nn|all",
            "JQ:DOUBLE|self|VARCHAR|c-isn|all",
            "JQ:DOUBLE|self|VARCHAR|c-nn|all",
            "JQ:DOUBLE|self|VARIANT|c-isn|all",
            "JQ:DOUBLE|self|VARIANT|c-nn|all",
            "JQ:DOUBLE|self|bare|c-isn|all",
            "JQ:DOUBLE|self|bare|c-ne|all",
            "JQ:DOUBLE|self|bare|c-nn|all",
            "JQ:INTEGER|member|BIGINT|c-isn|all",
            "JQ:INTEGER|member|BIGINT|c-nn|all",
            "JQ:INTEGER|member|BOOLEAN|c-eq|all",
            "JQ:INTEGER|member|BOOLEAN|c-in|all",
            "JQ:INTEGER|member|BOOLEAN|c-isn|all",
            "JQ:INTEGER|member|BOOLEAN|c-nn|all",
            "JQ:INTEGER|member|BOOLEAN|c-true|all",
            "JQ:INTEGER|member|DOUBLE|c-isn|all",
            "JQ:INTEGER|member|DOUBLE|c-nn|all",
            "JQ:INTEGER|member|INTEGER|c-isn|all",
            "JQ:INTEGER|member|INTEGER|c-ne|all",
            "JQ:INTEGER|member|INTEGER|c-nn|all",
            "JQ:INTEGER|member|VARCHAR|c-isn|all",
            "JQ:INTEGER|member|VARCHAR|c-nn|all",
            "JQ:INTEGER|member|VARIANT|c-isn|all",
            "JQ:INTEGER|member|VARIANT|c-nn|all",
            "JQ:INTEGER|member|bare|c-isn|all",
            "JQ:INTEGER|member|bare|c-ne|all",
            "JQ:INTEGER|member|bare|c-nn|all",
            "JQ:INTEGER|self|BIGINT|c-isn|all",
            "JQ:INTEGER|self|BIGINT|c-nn|all",
            "JQ:INTEGER|self|BOOLEAN|c-eq|all",
            "JQ:INTEGER|self|BOOLEAN|c-in|all",
            "JQ:INTEGER|self|BOOLEAN|c-isn|all",
            "JQ:INTEGER|self|BOOLEAN|c-nn|all",
            "JQ:INTEGER|self|BOOLEAN|c-true|all",
            "JQ:INTEGER|self|DOUBLE|c-isn|all",
            "JQ:INTEGER|self|DOUBLE|c-nn|all",
            "JQ:INTEGER|self|INTEGER|c-isn|all",
            "JQ:INTEGER|self|INTEGER|c-ne|all",
            "JQ:INTEGER|self|INTEGER|c-nn|all",
            "JQ:INTEGER|self|VARCHAR|c-isn|all",
            "JQ:INTEGER|self|VARCHAR|c-nn|all",
            "JQ:INTEGER|self|VARIANT|c-isn|all",
            "JQ:INTEGER|self|VARIANT|c-nn|all",
            "JQ:INTEGER|self|bare|c-isn|all",
            "JQ:INTEGER|self|bare|c-ne|all",
            "JQ:INTEGER|self|bare|c-nn|all",
            "JQ:VARIANT|item|VARCHAR|c-eq|all",
            "JQ:VARIANT|item|VARCHAR|c-true|all",
            "JQ:VARIANT|member|VARCHAR|c-isn|all",
            "JQ:VARIANT|member|VARCHAR|c-nn|all",
            "JQ:VARIANT|nest|VARCHAR|c-eq|all",
            "JQ:VARIANT|nest|VARCHAR|c-true|all",
            "JQ:VARIANT|rootid|VARCHAR|c-andid|all",
            "JQ:VARIANT|rootid|VARCHAR|c-eq|all",
            "JQ:VARIANT|rootid|VARCHAR|c-in|all",
            "JQ:VARIANT|rootid|VARCHAR|c-ne|all",
            "JQ:VARIANT|rootkey|VARCHAR|c-andid|all",
            "JQ:VARIANT|rootkey|VARCHAR|c-eq|all",
            "JQ:VARIANT|rootkey|VARCHAR|c-in|all",
            "JQ:VARIANT|self|VARCHAR|c-isn|all",
            "JQ:VARIANT|self|VARCHAR|c-nn|all",
            "JQ:ANY|elem|ANY|c-eq|all",
            "JQ:VARCHAR|member|ANY|c-isn|all",
            "JQ:none|member|ANY|c-isn|all",
            "JV:ANY|elem|ANY|c-isn|all",
            "JV:BIGINT|member|ANY|c-eq|all",
            "JV:BOOLEAN|member|ANY|c-eq|all",
            "JV:DATE|member|ANY|c-eq|all",
            "JV:DECIMAL(10, 2)|member|ANY|c-eq|all",
            "JV:DOUBLE|member|ANY|c-eq|all",
            "JV:INTEGER|member|ANY|c-eq|all",
            "JV:TIMESTAMP|member|ANY|c-eq|all",
            "JV:VARCHAR|member|ANY|c-eq|all",
            "JV:VARIANT|elem|BIGINT|c-isn|all",
            "JV:none|member|ANY|c-eq|all",
            "JV:ANY|elem|DECIMAL(10, 2)|c-isn|all",
            "JQ:ANY|elem|TIMESTAMP|c-isn|all",
            "JQ:ANY|elem|VARCHAR(10)|c-eq|all",
            "JQ:ANY|elem|VARCHAR(10)|j-eq|all",
            "JQ:ANY|elem|ANY|p-grp|all",
            "JQ:ANY|elem|VARCHAR(10)|p-ord|all",
            "JQ:ANY|elem|ANY|p-sel|all",
            "JQ:VARIANT|item|VARCHAR|c-eq|str",
            "JQ:VARIANT|self|VARCHAR|c-nn|str",
            "JQ:ANY|item|VARCHAR|c-eq|str",
            "JQ:ANY|self|VARCHAR|c-nn|str",
            "JQ:INTEGER|self|bare|c-nn|str",
            "JV:ANY|self|bare|c-eq|str",
            "JV:VARIANT|item|bare|c-eq|str",
            "JQ:VARIANT|nest|VARCHAR|p-sel|str",
            "JQ:VARIANT|item|VARCHAR|c-eq|num",
            "JQ:VARIANT|self|VARCHAR|c-nn|num",
            "JQ:ANY|item|VARCHAR|c-eq|num",
            "JQ:ANY|self|VARCHAR|c-nn|num",
            "JQ:INTEGER|self|bare|c-nn|num",
            "JV:ANY|self|bare|c-eq|num",
            "JV:VARIANT|item|bare|c-eq|num",
            "JQ:VARIANT|nest|VARCHAR|p-sel|num",
            "JQ:VARIANT|item|VARCHAR|c-eq|negz",
            "JQ:VARIANT|self|VARCHAR|c-nn|negz",
            "JQ:ANY|item|VARCHAR|c-eq|negz",
            "JQ:ANY|self|VARCHAR|c-nn|negz",
            "JQ:INTEGER|self|bare|c-nn|negz",
            "JV:ANY|self|bare|c-eq|negz",
            "JV:VARIANT|item|bare|c-eq|negz",
            "JQ:VARIANT|nest|VARCHAR|p-sel|negz",
            "JQ:VARIANT|item|VARCHAR|c-eq|bool",
            "JQ:VARIANT|self|VARCHAR|c-nn|bool",
            "JQ:ANY|item|VARCHAR|c-eq|bool",
            "JQ:ANY|self|VARCHAR|c-nn|bool",
            "JQ:INTEGER|self|bare|c-nn|bool",
            "JV:ANY|self|bare|c-eq|bool",
            "JV:VARIANT|item|bare|c-eq|bool",
            "JQ:VARIANT|nest|VARCHAR|p-sel|bool",
            "JQ:VARIANT|item|VARCHAR|c-eq|null",
            "JQ:VARIANT|self|VARCHAR|c-nn|null",
            "JQ:ANY|item|VARCHAR|c-eq|null",
            "JQ:ANY|self|VARCHAR|c-nn|null",
            "JQ:INTEGER|self|bare|c-nn|null",
            "JV:ANY|self|bare|c-eq|null",
            "JV:VARIANT|item|bare|c-eq|null",
            "JQ:VARIANT|nest|VARCHAR|p-sel|null",
            "JQ:VARIANT|item|VARCHAR|c-eq|absent",
            "JQ:VARIANT|self|VARCHAR|c-nn|absent",
            "JQ:ANY|item|VARCHAR|c-eq|absent",
            "JQ:ANY|self|VARCHAR|c-nn|absent",
            "JQ:INTEGER|self|bare|c-nn|absent",
            "JV:ANY|self|bare|c-eq|absent",
            "JV:VARIANT|item|bare|c-eq|absent",
            "JQ:VARIANT|nest|VARCHAR|p-sel|absent",
            "JQ:VARIANT|item|VARCHAR|c-eq|obj",
            "JQ:VARIANT|self|VARCHAR|c-nn|obj",
            "JQ:ANY|item|VARCHAR|c-eq|obj",
            "JQ:ANY|self|VARCHAR|c-nn|obj",
            "JQ:INTEGER|self|bare|c-nn|obj",
            "JV:ANY|self|bare|c-eq|obj",
            "JV:VARIANT|item|bare|c-eq|obj",
            "JQ:VARIANT|nest|VARCHAR|p-sel|obj",
            "JQ:VARIANT|item|VARCHAR|c-eq|arr",
            "JQ:VARIANT|self|VARCHAR|c-nn|arr",
            "JQ:ANY|item|VARCHAR|c-eq|arr",
            "JQ:ANY|self|VARCHAR|c-nn|arr",
            "JQ:INTEGER|self|bare|c-nn|arr",
            "JV:ANY|self|bare|c-eq|arr",
            "JV:VARIANT|item|bare|c-eq|arr",
            "JQ:VARIANT|nest|VARCHAR|p-sel|arr",
            "JQ:VARIANT|item|VARCHAR|c-eq|jstr",
            "JQ:VARIANT|self|VARCHAR|c-nn|jstr",
            "JQ:ANY|item|VARCHAR|c-eq|jstr",
            "JQ:ANY|self|VARCHAR|c-nn|jstr",
            "JQ:INTEGER|self|bare|c-nn|jstr",
            "JV:ANY|self|bare|c-eq|jstr",
            "JV:VARIANT|item|bare|c-eq|jstr",
            "JQ:VARIANT|nest|VARCHAR|p-sel|jstr",
            "JQ:VARIANT|item|VARCHAR|c-ne|all",
            "JQ:VARIANT|item|VARCHAR|c-in|all",
            "JQ:VARIANT|item|VARCHAR|c-isn|all",
            "JQ:VARIANT|item|VARCHAR|c-nn|all",
            "JQ:VARIANT|item|VARCHAR|p-sel|all",
            "JQ:VARIANT|item|VARCHAR|p-grp|all",
            "JQ:VARIANT|item|VARCHAR|p-ord|all",
            "JQ:VARIANT|item|VARCHAR|j-eq|all",
            "JQ:VARIANT|self|VARCHAR|c-eq|all",
            "JQ:VARIANT|self|VARCHAR|c-ne|all",
            "JQ:VARIANT|self|VARCHAR|c-in|all",
            "JQ:VARIANT|self|VARCHAR|c-true|all",
            "JQ:VARIANT|self|VARCHAR|p-sel|all",
            "JQ:VARIANT|self|VARCHAR|p-grp|all",
            "JQ:VARIANT|self|VARCHAR|p-ord|all",
            "JQ:VARIANT|self|VARCHAR|j-eq|all",
            "JQ:ANY|item|VARCHAR|c-eq|all",
            "JQ:ANY|item|VARCHAR|c-ne|all",
            "JQ:ANY|item|VARCHAR|c-in|all",
            "JQ:ANY|item|VARCHAR|c-isn|all",
            "JQ:ANY|item|VARCHAR|c-nn|all",
            "JQ:ANY|item|VARCHAR|c-true|all",
            "JQ:ANY|item|VARCHAR|p-sel|all",
            "JQ:ANY|item|VARCHAR|p-grp|all",
            "JQ:ANY|item|VARCHAR|p-ord|all",
            "JQ:ANY|item|VARCHAR|j-eq|all",
            "JQ:ANY|self|VARCHAR|c-eq|all",
            "JQ:ANY|self|VARCHAR|c-ne|all",
            "JQ:ANY|self|VARCHAR|c-in|all",
            "JQ:ANY|self|VARCHAR|c-isn|all",
            "JQ:ANY|self|VARCHAR|c-nn|all",
            "JQ:ANY|self|VARCHAR|c-true|all",
            "JQ:ANY|self|VARCHAR|p-sel|all",
            "JQ:ANY|self|VARCHAR|p-grp|all",
            "JQ:ANY|self|VARCHAR|p-ord|all",
            "JQ:ANY|self|VARCHAR|j-eq|all",
            "JV:ANY|self|VARCHAR|c-eq|all",
            "JV:ANY|self|VARCHAR|c-ne|all",
            "JV:ANY|self|VARCHAR|c-in|all",
            "JV:ANY|self|VARCHAR|c-isn|all",
            "JV:ANY|self|VARCHAR|c-nn|all",
            "JV:ANY|self|VARCHAR|c-true|all",
            "JV:ANY|self|VARCHAR|p-sel|all",
            "JV:ANY|self|VARCHAR|p-grp|all",
            "JV:ANY|self|VARCHAR|p-ord|all",
            "JV:ANY|self|VARCHAR|j-eq|all",
            "JQ:INTEGER|self|bare|c-eq|all",
            "JQ:INTEGER|self|bare|c-in|all",
            "JQ:INTEGER|self|bare|c-true|all",
            "JQ:INTEGER|self|bare|p-sel|all",
            "JQ:INTEGER|self|bare|p-grp|all",
            "JQ:INTEGER|self|bare|p-ord|all",
            "JQ:INTEGER|self|bare|j-eq|all",
            "JQ:DOUBLE|member|DOUBLE|c-gtn|all",
            "JQ:DOUBLE|member|DOUBLE|c-gt|all",
            "JQ:DOUBLE|member|DOUBLE|c-le|all",
            "JQ:DOUBLE|member|bare|c-gtn|all",
            "JQ:DOUBLE|member|bare|c-gt|all",
            "JQ:DOUBLE|member|bare|c-le|all",
            "JQ:DOUBLE|self|DOUBLE|c-gtn|all",
            "JQ:DOUBLE|self|DOUBLE|c-gt|all",
            "JQ:DOUBLE|self|DOUBLE|c-le|all",
            "JQ:DOUBLE|self|bare|c-gtn|all",
            "JQ:DOUBLE|self|bare|c-gt|all",
            "JQ:DOUBLE|self|bare|c-le|all",
            "JQ:INTEGER|member|BOOLEAN|c-gt|all",
            "JQ:INTEGER|member|INTEGER|c-gtn|all",
            "JQ:INTEGER|member|INTEGER|c-gt|all",
            "JQ:INTEGER|member|INTEGER|c-le|all",
            "JQ:INTEGER|member|VARCHAR|c-gtn|all",
            "JQ:INTEGER|member|bare|c-gtn|all",
            "JQ:INTEGER|member|bare|c-gt|all",
            "JQ:INTEGER|member|bare|c-le|all",
            "JQ:INTEGER|self|BOOLEAN|c-gt|all",
            "JQ:INTEGER|self|INTEGER|c-gtn|all",
            "JQ:INTEGER|self|INTEGER|c-gt|all",
            "JQ:INTEGER|self|INTEGER|c-le|all",
            "JQ:INTEGER|self|VARCHAR|c-gtn|all",
            "JQ:INTEGER|self|bare|c-gtn|all",
            "JQ:INTEGER|self|bare|c-gt|all",
            "JQ:INTEGER|self|bare|c-le|all",
            "JQ:INTEGER|self|bare|c-gt|num",
            "JQ:DOUBLE|member|bare|c-le|num",
            "JQ:VARIANT|item|VARCHAR|x-like|all",
            "JQ:VARIANT|item|VARCHAR|x-or|all",
            "JQ:VARIANT|item|bare|x-like|all",
            "JQ:VARIANT|nest|VARCHAR|x-like|all",
            "JQ:VARIANT|nest|VARCHAR|x-or|all",
            "JQ:VARIANT|nest|bare|x-like|all",
            "JQ:VARIANT|rootm|VARCHAR|x-like|all",
            "JQ:VARIANT|rootm|VARCHAR|x-or|all",
            "JQ:VARIANT|rootm|bare|x-like|all",
            "JQ:ANY|elem|VARCHAR(10)|c-gt|all",
            "JQ:VARCHAR|member|ANY|c-gt|all",
            "JQ:none|member|ANY|c-gt|all",
            "JV:ANY|member|VARCHAR(10)|c-gt|all",
            "JV:VARCHAR|member|ANY|c-gt|all",
            "JV:none|member|ANY|c-gt|all",
        ];

        /// <summary>
        /// Every SQL/JSON accessor of a statement's own answers as Calcite does over the documents the service holds:
        /// it answers the rows Calcite answers, and fails wherever Calcite fails. A cast to text of a <c>JSON_QUERY …
        /// RETURNING VARIANT</c> or of an item of one, and a <c>JSON_QUERY</c> returning a scalar type, answered where
        /// Calcite fails, each read as the path the service holds.
        /// </summary>
        /// <remarks>
        /// Calcite reads the documents as the service returns them, so that a number it writes back as other digits is
        /// read as stored. A failure Calcite raises is any failure here: what each side says differs where the adapter
        /// reads the service's value in its own reader, which is no answer where Calcite has none.
        /// </remarks>
        [Fact]
        public async Task EveryAccessorOfAStatementAnswersAsCalcites()
        {
            if (_client is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var containers = new Dictionary<string, (CosmosContainerMetadata Metadata, Container Container, MaterialisedTable Documents, int Count)>();
            foreach (var (metadata, container) in await AccessorsContainers.Value)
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

                containers[metadata.Name] = (metadata, container, new MaterialisedTable([("id", SqlTypeName.VARCHAR)], [.. stored.Select(d =>
                {
                    using var document = System.Text.Json.JsonDocument.Parse(d);
                    return (d, new string?[] { document.RootElement.GetProperty("id").GetRawText() });
                })]), stored.Count);
            }

            var wrong = new List<string>();
            foreach (var cell in AccessorCells)
            {
                var (sql, ordered) = AccessorStatement(cell);
                var (metadata, container, documents, count) = containers[AccessorsTableOf(cell.Split('|')[4])];
                count.Should().Be(AccessorsDocuments(cell.Split('|')[4]).Length, metadata.Name + " holds what was seeded");
                var statement = new OperatorStatement("a statement's own accessor", null, null, sql);
                var oracle = await AttemptThroughAConnection(statement, sql.Replace($"\"{metadata.Name}\"", "(SELECT \"id\", \"d\" AS \"DOC\" FROM \"documents\")"), "documents", documents);
                var sent = new List<string>();
                var pushed = await AttemptThroughAConnection(statement, sql, metadata.Name,
                    new CosmosTable(TestReasoning.Bind(metadata).WithServiceTarget(CosmosEmulator.ServiceTarget), Recorded(new CosmosQueryExecutor(container), sent)));

                static List<string>? Rows(Outcome outcome, bool ordered) => outcome.Rows is null ? null : ordered ? outcome.Rows : [.. outcome.Rows.Order(StringComparer.Ordinal)];
                var (expected, answered) = (Rows(oracle, ordered), Rows(pushed, ordered));
                var verdict = expected is null
                    ? answered is null ? null : "answers where Calcite fails: " + Failure(oracle)
                    : answered is null ? "fails where Calcite answers: " + Failure(pushed) : answered.SequenceEqual(expected) ? null : "answers otherwise than Calcite: [" + string.Join("; ", expected) + "]";
                TestContext.Current.TestOutputHelper?.WriteLine($"{verdict ?? "alike"}: {cell}\n  {sql}\n  sent: {string.Join(" || ", sent)}");
                if (verdict is not null)
                    wrong.Add($"{cell}: {sql}\n  {verdict}\n  pushed: {Failure(pushed) ?? "[" + string.Join("; ", answered!) + "]"}\n  sent: {string.Join(" || ", sent)}");
            }

            wrong.Should().BeEmpty($"{wrong.Count} of {AccessorCells.Length} cells part from Calcite:\n" + string.Join("\n", wrong));
        }

        /// <summary>A cell's statement over its class's container, and whether it orders its rows.</summary>
        static (string Sql, bool Ordered) AccessorStatement(string cell)
        {
            var parts = cell.Split('|');
            var (accessor, form, cast, position, kind) = (parts[0], parts[1], parts[2], parts[3], parts[4]);
            var function = accessor.StartsWith("JV:", StringComparison.Ordinal) ? "JSON_VALUE" : "JSON_QUERY";
            var returning = accessor[3..] == "none" ? null : accessor[3..];
            var (path, suffix) = form switch
            {
                "self" => ("$.v", ""),
                "item" => ("$.o", "['n']"),
                "elem" => ("$.a", "[1]"),
                "nest" => ("$.o", "['p']['q']"),
                "member" => ("$.o.n", ""),
                "rootid" => ("$", "['id']"),
                "rootkey" => ("$", "['category']"),
                "rootm" => ("$", "['v']"),
                _ => throw new ArgumentException("no such form: " + form, nameof(cell)),
            };

            string Of(string alias)
            {
                var read = $"{function}({alias}.\"DOC\", '{path}'{(returning is null ? "" : " RETURNING " + returning)}){suffix}";
                return cast == "bare" ? read : $"CAST({read} AS {cast})";
            }

            static string TypeOf(string? type) => type is null ? "VARCHAR" : type.StartsWith("DECIMAL", StringComparison.Ordinal) ? "DECIMAL" : type.Split('(')[0];
            var type = cast == "bare" ? TypeOf(returning) : TypeOf(cast);
            var (equal, listed) = type switch
            {
                "VARIANT" => ("CAST('abc' AS VARIANT)", "(CAST('abc' AS VARIANT), CAST(5 AS VARIANT))"),
                "INTEGER" or "BIGINT" => ("5", "(5, 0)"),
                "DOUBLE" => ("2.5E0", "(2.5E0, 5E0)"),
                "DECIMAL" => ("5", "(5, 2.5)"),
                "BOOLEAN" => ("TRUE", "(FALSE, TRUE)"),
                "DATE" => ("DATE '2020-01-01'", "(DATE '2020-01-01', DATE '2021-01-01')"),
                "TIMESTAMP" => ("TIMESTAMP '2020-01-01 00:00:00'", "(TIMESTAMP '2020-01-01 00:00:00', TIMESTAMP '2021-01-01 00:00:00')"),
                _ => ("'abc'", "('abc', '5')"),
            };

            var bound = type switch
            {
                "VARIANT" => "CAST(2 AS VARIANT)",
                "INTEGER" or "BIGINT" or "DECIMAL" => "2",
                "DOUBLE" => "2.5E0",
                "BOOLEAN" => "FALSE",
                "DATE" or "TIMESTAMP" => equal,
                _ => "'abc'",
            };

            if (form is "rootid" or "rootkey")
            {
                var (one, other) = form == "rootid" ? ("str0", "str1") : ("abc", "zz");
                string Text(string value) => type == "VARIANT" ? $"CAST('{value}' AS VARIANT)" : $"'{value}'";
                (equal, listed) = (Text(one), $"({Text(one)}, {Text(other)})");
            }

            var x = Of("c");
            var table = $"\"{AccessorsTableOf(kind)}\"";
            string Filter(string condition) => $"SELECT c.\"id\" FROM {table} AS c WHERE {condition}";

            return position switch
            {
                "c-eq" => (Filter($"{x} = {equal}"), false),
                "c-ne" => (Filter($"{x} <> {equal}"), false),
                "c-in" => (Filter($"{x} IN {listed}"), false),
                "c-gt" => (Filter($"{x} > {bound}"), false),
                "c-le" => (Filter($"{x} <= {bound}"), false),
                "c-gtn" => (Filter($"{x} > 2"), false),
                "c-isn" => (Filter($"{x} IS NULL"), false),
                "c-nn" => (Filter($"{x} IS NOT NULL"), false),
                "c-true" => (Filter(type == "BOOLEAN" ? $"{x} IS TRUE" : $"({x} = {equal}) IS TRUE"), false),
                "c-andid" => (Filter($"{x} = {equal} AND c.\"id\" = 'str0'"), false),
                "p-sel" => ($"SELECT c.\"id\", {x} AS v FROM {table} AS c", false),
                "p-grp" => ($"SELECT {x} AS v, COUNT(*) AS n FROM {table} AS c GROUP BY {x}", false),
                "p-ord" => ($"SELECT c.\"id\" FROM {table} AS c ORDER BY {x} NULLS FIRST, c.\"id\"", true),
                "j-eq" => ($"SELECT c.\"id\", d.\"id\" AS e FROM {table} AS c JOIN {table} AS d ON {x} = {Of("d")}", false),
                "x-like" => (Filter($"{x} LIKE 'a%'"), false),
                "x-or" => (Filter($"({x} = 'abc') OR c.\"id\" = 'zz'"), false),
                _ => throw new ArgumentException("no such position: " + position, nameof(cell)),
            };
        }

    }

}
