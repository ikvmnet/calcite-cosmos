using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// A child a schema requires beneath a parent that may be null, or that may be no object at all, answers as Calcite's own
    /// plan answers over the same documents: <c>required</c> constrains an object and says nothing of a null or a text in its
    /// place, so the child is there only where the parent is an object.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The declaration reader stated the child under the parent's presence alone, whatever the parent was declared. Over a
    /// <c>p</c> of <c>"type": ["object", "null"]</c> holding an object in two documents and a null in two, <c>p.q IS NULL</c>
    /// answered no row where Calcite answers two, <c>IS NOT NULL</c> all four, and on the emulator <c>DELETE … WHERE k = 'a'
    /// AND p.q IS NOT NULL</c> removed the document whose <c>p</c> is null, which Calcite's plan keeps.
    /// </para>
    /// <para>
    /// Each case declares <c>p</c> one way: an object or a null, OpenAPI's <c>nullable</c>, no type, an object or a
    /// text, a text or a null, a union with a null whose other branch is an object or is untyped, an <c>allOf</c>, a
    /// <c>$ref</c>, an <c>if</c>/<c>then</c> and its <c>else</c>, two levels down, a <c>dependentSchemas</c>, an
    /// <c>else</c>, a <c>then</c> whose <c>if</c> reads a value and one whose <c>if</c> requires a child, and a
    /// discriminated union, each within an untyped <c>p</c>, and an object alone as the control; the cases the
    /// measurements ran are among them as they ran them. Calcite's answer is its own plan over a table of the same
    /// documents, which no rule of the adapter reads. Offline each request is answered over the documents as the
    /// service answers it on the target (<see cref="DocumentRequests"/>); on an account the service answers, and a
    /// <c>COALESCE</c>, a <c>COUNT</c> and a <c>DELETE</c>, which that model does not answer, are asked too.
    /// </para>
    /// </remarks>
    public class CosmosRequiredChildTests : IClassFixture<CosmosRequiredChildTests.Fixture>
    {

        /// <summary>
        /// The class's one-time setup and teardown.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await ClassInitialize();

            public ValueTask DisposeAsync() { ClassCleanup(); return default; }

        }

        /// <summary><c>q</c>, a string, required of <c>p</c>.</summary>
        const string Q = """ "properties": { "q": { "type": "string" } }, "required": ["q"] """;

        /// <summary>Two documents whose <c>p</c> is an object and two whose <c>p</c> is null, one of each under each <c>k</c>.</summary>
        static readonly string[] Nulls =
        [
            """{"id":"d0","k":"a","p":{"q":"x"}}""",
            """{"id":"d1","k":"a","p":null}""",
            """{"id":"d2","k":"b","p":{"q":"y"}}""",
            """{"id":"d3","k":"b","p":null}""",
        ];

        /// <summary>The same, a text and a number standing where the nulls stood.</summary>
        static readonly string[] Texts =
        [
            """{"id":"d0","k":"a","p":{"q":"x"}}""",
            """{"id":"d1","k":"a","p":"hello"}""",
            """{"id":"d2","k":"b","p":{"q":"y"}}""",
            """{"id":"d3","k":"b","p":5}""",
        ];

        /// <summary>
        /// An object holding <c>a</c> and <c>q</c>, a text, an array of an object holding <c>a</c>, and an object holding
        /// neither.
        /// </summary>
        static readonly string[] Children =
        [
            """{"id":"d0","k":"a","p":{"a":"y","q":"x"}}""",
            """{"id":"d1","k":"a","p":"hello"}""",
            """{"id":"d2","k":"b","p":[{"a":"y"}]}""",
            """{"id":"d3","k":"b","p":{"b":"y"}}""",
        ];

        /// <summary>The texts' documents, the first object holding <c>kind</c> too.</summary>
        static readonly string[] Kinded =
        [
            """{"id":"d0","k":"a","p":{"kind":"a","q":"x"}}""",
            Texts[1],
            Texts[2],
            Texts[3],
        ];

        /// <summary>A document requiring <c>k</c> and <c>p</c>, <c>p</c> declared as given.</summary>
        static string Declaring(string p, string defs = "", string k = "\"a\", \"b\"") =>
            $$"""{ "type": "object", {{defs}} "required": ["k", "p"], "properties": { "k": { "enum": [{{k}}] }, "p": {{p}} } }""";

        /// <summary><c>q</c>, the one text <c>"abc"</c>, required of <c>p</c>.</summary>
        const string Abc = """ "properties": { "q": { "enum": ["abc"] } }, "required": ["q"] """;

        /// <summary>The keys the measurements' cases of one text declare.</summary>
        const string XY = "\"x\", \"y\"";

        /// <summary>
        /// Each case: its schema, the path of the required child, and the documents it is asked over. A case's name is its
        /// container's too, so it is an identifier, which a query's <c>FROM</c> needs (<c>TODO.md</c>, <i>A container whose name
        /// is no identifier fails every query</i>).
        /// </summary>
        static readonly IReadOnlyDictionary<string, (string Schema, string Child, string[] Documents)> Cases = new Dictionary<string, (string, string, string[])>
        {
            ["object"] = (Declaring($$"""{ "type": "object", {{Q}} }"""), "$.p.q", [Nulls[0], Nulls[2], """{"id":"d4","k":"a","p":{"q":"1"}}"""]),
            ["object_or_null"] = (Declaring($$"""{ "type": ["object", "null"], {{Q}} }"""), "$.p.q", Nulls),
            ["nullable"] = (Declaring($$"""{ "type": "object", "nullable": true, {{Q}} }"""), "$.p.q", Nulls),
            ["untyped"] = (Declaring($$"""{ {{Q}} }"""), "$.p.q", Nulls),
            ["untyped_text"] = (Declaring($$"""{ {{Q}} }"""), "$.p.q", Texts),
            ["object_or_text"] = (Declaring($$"""{ "type": ["object", "string"], {{Q}} }"""), "$.p.q", [Texts[0], Texts[1], Texts[2], """{"id":"d3","k":"b","p":"abc"}"""]),
            ["text_or_null"] = (Declaring($$"""{ "type": ["string", "null"], {{Q}} }"""), "$.p.q",
                ["""{"id":"d0","k":"a","p":"hello"}""", Nulls[1], """{"id":"d2","k":"b","p":"abc"}""", Nulls[3]]),
            ["anyof_null"] = (Declaring($$"""{ "anyOf": [ { "type": "null" }, { "type": "object", {{Q}} } ] }"""), "$.p.q", Nulls),
            ["anyof_untyped"] = (Declaring($$"""{ "anyOf": [ { "type": "null" }, { {{Q}} } ] }"""), "$.p.q", [Nulls[0], Nulls[1], Nulls[2], """{"id":"d3","k":"b","p":"hello"}"""]),
            ["oneof_null"] = (Declaring($$"""{ "oneOf": [ { "type": "null" }, { "type": "object", {{Abc}} } ] }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":{"q":"abc"}}""", """{"id":"d1","k":"x","p":null}"""]),
            ["allof"] = (Declaring($$"""{ "type": ["object", "null"], "allOf": [ { {{Q}} } ] }"""), "$.p.q", Nulls),
            ["ref"] = (Declaring("""{ "$ref": "#/$defs/p" }""", $$""" "$defs": { "p": { "type": ["object", "null"], {{Q}} } }, """), "$.p.q", Nulls),
            ["if_then"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] }, "p": { "type": ["object", "null"] } },
                  "if": { "properties": { "k": { "const": "a" } } }, "then": { "properties": { "p": { {{Q}} } } } }
                """, "$.p.q", Nulls),
            ["if_then_else"] = ($$"""
                { "type": "object", "required": ["k", "p"], "properties": { "k": { "enum": ["a", "b"] } },
                  "if": { "properties": { "k": { "const": "a" } } },
                  "then": { "properties": { "p": { "type": ["object", "null"], {{Q}} } } },
                  "else": { "properties": { "p": { "type": "object", "nullable": true, {{Q}} } } } }
                """, "$.p.q", Nulls),
            ["nested"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": ["a", "b"] }, "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": ["object", "null"], {{Q}} } } } } }
                """, "$.o.p.q",
                [
                    """{"id":"d0","k":"a","o":{"p":{"q":"x"}}}""",
                    """{"id":"d1","k":"a","o":{"p":null}}""",
                    """{"id":"d2","k":"b","o":{"p":{"q":"y"}}}""",
                    """{"id":"d3","k":"b","o":{"p":null}}""",
                ]),
            ["nested_abc"] = ($$"""
                { "type": "object", "required": ["k", "o"],
                  "properties": { "k": { "enum": [{{XY}}] }, "o": { "type": "object", "required": ["p"], "properties": { "p": { "type": ["object", "null"], {{Abc}} } } } } }
                """, "$.o.p.q", ["""{"id":"d0","k":"x","o":{"p":{"q":"abc"}}}""", """{"id":"d1","k":"x","o":{"p":null}}"""]),
            ["enum"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }"""), "$.p.q", ["""{"id":"d0","k":"a","p":{"q":"abc"}}""", Nulls[1], Nulls[3]]),
            ["enum_xy"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":{"q":"abc"}}""", """{"id":"d1","k":"x","p":null}"""]),
            ["only_null"] = (Declaring($$"""{ "type": ["object", "null"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":null}""", """{"id":"d1","k":"y","p":null}"""]),
            ["untyped_only_text"] = (Declaring($$"""{ {{Abc}} }""", k: XY), "$.p.q", ["""{"id":"d0","k":"x","p":"hello"}""", """{"id":"d1","k":"y","p":5}"""]),
            ["object_or_text_only_text"] = (Declaring($$"""{ "type": ["object", "string"], {{Abc}} }""", k: XY), "$.p.q",
                ["""{"id":"d0","k":"x","p":"hello"}""", """{"id":"d1","k":"y","p":"abc"}"""]),
            ["dependent"] = (Declaring("""{ "properties": { "q": { "type": "string" } }, "dependentSchemas": { "a": { "required": ["q"] } } }"""),
                "$.p.q", Children),
            ["else_branch"] = (Declaring("""
                { "properties": { "q": { "type": "string" } }, "if": { "properties": { "a": { "const": "x" } } }, "else": { "required": ["q"] } }
                """), "$.p.q", Children),
            ["then_values"] = (Declaring("""
                { "properties": { "kind": { "const": "a" }, "q": { "type": "string" } }, "if": { "properties": { "kind": { "const": "a" } } }, "then": { "required": ["q"] } }
                """), "$.p.q", Kinded),
            ["then_required"] = (Declaring("""
                { "properties": { "q": { "type": "string" } }, "if": { "required": ["a"] }, "then": { "required": ["q"] } }
                """), "$.p.q", Children),
            ["discriminated"] = (Declaring("""
                { "anyOf": [ { "properties": { "kind": { "const": "a" }, "q": { "type": "string" } }, "required": ["q"] },
                             { "properties": { "kind": { "const": "b" }, "q": { "type": "string" } }, "required": ["q"] } ] }
                """), "$.p.q", [Kinded[0], Kinded[1], """{"id":"d2","k":"b","p":{"kind":"b","q":"y"}}""", Kinded[3]]),
        };

        /// <summary>
        /// The conditions asked offline, <c>{q}</c> the child, <c>{child}</c> the child's path, <c>{parent}</c> its parent's
        /// path and <c>{k}</c> the discriminator, each read from the document <c>{d}</c>: those of the measurements that
        /// found the claim, one of each kind beside them, three that show the parent a value, of which only the equality to a
        /// text shows the adapter it is not null, and one that shows a child of the parent there.
        /// </summary>
        public static TheoryData<string, string> Offline =>
        [
            .. Cases.Keys.SelectMany(name => new[]
            {
                "{q} IS NULL",
                "{q} IS NOT NULL",
                "{q} = 'x' OR {q} IS NULL",
                "{q} = 'abc'",
                "{q} <> 'abc'",
                "JSON_EXISTS({d}, '{child}')",
                "CAST({q} AS INTEGER) = 1 AND {k} = 'z'",
                "(CAST({q} AS INTEGER) = 1) IS NOT TRUE AND {k} = 'z'",
                "CASE WHEN {q} IS NULL THEN 'none' ELSE {q} END = 'none'",
                "{k} = 'a' AND {q} IS NULL",
                "{q} IS NULL AND INITCAP({k}) = 'A'",
                "JSON_VALUE({d}, '{parent}') IS NOT NULL AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}') = 'hello' AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}') IN ('hello', '5') AND {q} IS NULL",
                "JSON_VALUE({d}, '{parent}.a') = 'y' AND {q} IS NULL",
            }.Select(condition => (name, condition))),
        ];

        /// <summary>
        /// The statements asked of an account, each a condition as <see cref="Offline"/> writes one: rows, a count written
        /// <c>COUNT</c> before it, or a <c>DELETE</c>.
        /// </summary>
        public static TheoryData<string, string> Live =>
        [
            .. Cases.Keys.SelectMany(name => new[]
            {
                "{q} IS NULL",
                "{q} IS NOT NULL",
                "COALESCE({q}, 'n') = 'n'",
                "CASE WHEN {q} IS NULL THEN 'none' ELSE {q} END = 'none'",
                "{q} IS NULL AND INITCAP({k}) = 'A'",
                "COUNT {q} IS NULL",
                "DELETE {k} = 'a' AND {q} IS NOT NULL",
                "DELETE {k} = 'a' AND {q} = 'abc'",
                "DELETE JSON_VALUE({d}, '{parent}') IS NOT NULL AND {q} IS NULL",
                "DELETE {q} IS NULL",
                "DELETE {q} = 'abc'",
                "COUNT JSON_VALUE({d}, '{parent}') IN ('hello', '5') AND {q} IS NULL",
                "DELETE JSON_VALUE({d}, '{parent}') = 'hello' AND {q} IS NULL",
                "DELETE JSON_VALUE({d}, '{parent}.a') = 'y' AND {q} IS NULL",
            }.Select(condition => (name, condition))),
        ];

        /// <summary>A condition written over the document <paramref name="d"/>.</summary>
        static string Written(string condition, string d, string child) => condition
            .Replace("{q}", $"JSON_VALUE({{d}}, '{child}')", StringComparison.Ordinal)
            .Replace("{k}", "JSON_VALUE({d}, '$.k')", StringComparison.Ordinal)
            .Replace("{child}", child, StringComparison.Ordinal)
            .Replace("{parent}", child[..child.LastIndexOf('.')], StringComparison.Ordinal)
            .Replace("{d}", d, StringComparison.Ordinal);

        /// <summary>What a statement answered: its rows in order, each its columns' text, or the exception it raised.</summary>
        static (List<string>? Rows, Exception? Raised) Run(DbConnection connection, string sql)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read())
                    rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);

                rows.Sort(StringComparer.Ordinal);
                return (rows, null);
            }
            catch (Exception e)
            {
                DocumentRequests.IsRefusal(e).Should().BeFalse("the model answers every request of {0}: {1}", sql, e.Message);
                return (null, e);
            }
        }

        /// <summary>Calcite's own plan of a statement over a table of the documents, <c>{T}</c> its table and <c>{id}</c> a document's id.</summary>
        static (List<string>? Rows, Exception? Raised) Calcite(DbConnection calcite, string[] documents, string statement, string condition, string child)
        {
            var table = MaterialisedTable.Of(documents).AddTo(calcite);
            return Run(calcite, statement
                .Replace("{id}", "JSON_VALUE(c.\"d\", '$.id')", StringComparison.Ordinal)
                .Replace("{T}", $"\"{table}\"", StringComparison.Ordinal)
                .Replace("{where}", Written(condition, "c.\"d\"", child), StringComparison.Ordinal));
        }

        /// <summary>
        /// An executor that answers every request over the documents it holds as the service answers it on a target, its
        /// <c>WHERE</c> evaluated on each document (<see cref="DocumentRequests"/>).
        /// </summary>
        sealed class ServiceExecutor(CosmosServiceTarget target) : ICosmosQueryExecutor
        {

            public string[] Documents { get; set; } = [];

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default) =>
                new(ListCursor.Documents(DocumentRequests.Answer(query, partitionKey, Documents, target)));

        }

        /// <summary>
        /// Each condition answers as Calcite's own plan answers over the same documents, offline, under both targets: the
        /// same rows where Calcite answers over every document; where it fails, the same rows over each document it answers
        /// alone, and a failure of the same kind where it fails on each.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offline))]
        public void AConditionOnARequiredChildAnswersAsCalcitesPlan(string name, string condition)
        {
            var (schema, child, documents) = Cases[name];
            const string Rows = "SELECT {id} FROM {T} AS c WHERE {where}";
            using var calcite = MaterialisedTable.Open();
            var whole = Calcite(calcite, documents, Rows, condition, child);
            var alone = whole.Raised is null ? [] : documents.Select(d => Calcite(calcite, [d], Rows, condition, child)).ToArray();

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var executor = new ServiceExecutor(target);
                var table = new CosmosTable(TestReasoning.Bind(new CosmosContainerMetadata("items", ["/pk"]))
                    .WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(schema)!)).WithServiceTarget(target), executor);
                using var source = new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder
                {
                    Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                    Schema = "adhoc",
                    CaseSensitive = true,
                }.ConnectionString).ConfigureRootSchema(root => root.add("items", table)).Build();
                using var connection = source.OpenConnection();

                var sql = $"SELECT c.\"id\" FROM \"items\" AS c WHERE {Written(condition, "c.\"DOC\"", child)}";
                (List<string>? Rows, Exception? Raised) Adapter(string[] over)
                {
                    executor.Documents = over;
                    return Run(connection, sql);
                }

                var because = $"{condition} over {name} under {target}";
                if (whole.Raised is null)
                {
                    var answered = Adapter(documents);
                    answered.Raised.Should().BeNull(because);
                    answered.Rows.Should().Equal(whole.Rows, because);
                }
                else if (alone.All(a => a.Raised is not null))
                {
                    var raised = Adapter(documents).Raised;
                    raised.Should().NotBeNull(because + ", which Calcite fails on every document");
                    raised!.GetBaseException().GetType().Should().Be(whole.Raised.GetBaseException().GetType(), because);
                }
                else
                {
                    for (var i = 0; i < documents.Length; i++)
                    {
                        if (alone[i].Raised is not null)
                            continue;

                        var answered = Adapter([documents[i]]);
                        answered.Raised.Should().BeNull(because + " over " + documents[i]);
                        answered.Rows.Should().Equal(alone[i].Rows, because + " over " + documents[i]);
                    }
                }
            }
        }

        static string Endpoint => CosmosEmulator.Endpoint!;
        static string Key => CosmosEmulator.Key!;

        static bool IsEmulator => CosmosEmulator.IsEmulator;

        /// <summary>
        /// The database this fixture builds, named per target framework, since every framework may run at once against
        /// one account.
        /// </summary>
        static readonly string DatabaseName = "calcite_cosmos_required_" +
            System.Text.RegularExpressions.Regex.Replace(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, "[^A-Za-z0-9]", "_");

        static CosmosClient? _client;
        static string? _initializationFailure;

        static async Task ClassInitialize()
        {
            // A model names its schema factory by type name, resolved through IKVM, and only finds it if the assembly is
            // loaded.
            _ = new CosmosSchemaFactory();

            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                RequestTimeout = TimeSpan.FromSeconds(IsEmulator ? 5 : 30),
                MaxRetryAttemptsOnRateLimitedRequests = 0,
            };

            if (IsEmulator)
            {
                options.LimitToEndpoint = true;
                options.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(IsEmulator ? 60 : 300));
                var client = new CosmosClient(Endpoint, Key, options);

                // What an earlier run left goes first: every container is seeded afresh.
                try { await client.GetDatabase(DatabaseName).DeleteAsync(cancellationToken: cts.Token); } catch (CosmosException) { }
                var database = (await client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;
                foreach (var name in Cases.Keys)
                {
                    await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name, "/k"), cancellationToken: cts.Token);
                    await Seed(database.GetContainer(name), Cases[name].Documents, cts.Token);
                }

                _client = client;
            }
            catch (Exception e)
            {
                _initializationFailure = e.Message;
                _client = null;
            }
        }

        /// <summary>Writes the documents, each under its <c>k</c>, over whatever holds its id.</summary>
        static async Task Seed(Container container, string[] documents, CancellationToken cancellationToken)
        {
            foreach (var json in documents)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                using var doc = JsonDocument.Parse(json);
                var key = new PartitionKey(doc.RootElement.GetProperty("k").GetString());
                using var written = await container.UpsertItemStreamAsync(stream, key, cancellationToken: cancellationToken);
                written.EnsureSuccessStatusCode();
            }
        }

        static void ClassCleanup()
        {
            try { _client?.GetDatabase(DatabaseName).DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }

            _client?.Dispose();
            _client = null;
        }

        static void RequireService()
        {
            if (_client is null)
                Assert.Skip("These need a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));
        }

        /// <summary>Every case's container, declared its schema.</summary>
        static string Model => $$"""
        {
          "version": "1.0",
          "defaultSchema": "COSMOS",
          "schemas": [
            {
              "name": "COSMOS",
              "type": "custom",
              "factory": "Apache.Calcite.Cosmos.Adapter.CosmosSchemaFactory, Apache.Calcite.Cosmos.Adapter",
              "operand": {
                "endpoint": "{{Endpoint}}",
                "key": "{{Key}}",
                "serviceTarget": "{{CosmosEmulator.ServiceTargetOperand}}",
                "database": "{{DatabaseName}}",
                "containers": [ {{string.Join(", ", Cases.Select(c => $$"""{ "name": "{{c.Key}}", "schema": {{c.Value.Schema}} }"""))}} ],
                "connectionMode": "gateway"
              }
            }
          ]
        }
        """;

        /// <summary>The ids a container holds, read through the SDK.</summary>
        static async Task<List<string>> Held(Container container)
        {
            var ids = new List<string>();
            using var feed = container.GetItemQueryIterator<string>("SELECT VALUE c.id FROM c");
            while (feed.HasMoreResults)
                ids.AddRange(await feed.ReadNextAsync(TestContext.Current.CancellationToken));

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>
        /// Each statement answers on the account as Calcite's own plan answers over the same documents: the same rows, the
        /// same count, and a <c>DELETE</c> removes exactly the documents Calcite's plan selects, every other one kept.
        /// </summary>
        [Theory]
        [MemberData(nameof(Live))]
        public async Task AStatementOnARequiredChildAnswersAsCalcitesPlanOnTheService(string name, string statement)
        {
            RequireService();

            var (_, child, documents) = Cases[name];
            var (kind, condition) = statement.StartsWith("COUNT ", StringComparison.Ordinal) ? ("COUNT", statement[6..])
                : statement.StartsWith("DELETE ", StringComparison.Ordinal) ? ("DELETE", statement[7..])
                : ("ROWS", statement);
            using var calcite = MaterialisedTable.Open();
            var selected = kind == "COUNT" ? "SELECT COUNT(*) FROM {T} AS c WHERE {where}" : "SELECT {id} FROM {T} AS c WHERE {where}";
            var expected = Calcite(calcite, documents, selected, condition, child);
            expected.Raised.Should().BeNull("Calcite answers {0} over {1}", statement, name);

            await using var connection = new CalciteConnection(new CalciteConnectionStringBuilder { Model = "inline:" + Model, CaseSensitive = true }.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await TestReasoning.Ready(connection, "COSMOS", name);

            var where = Written(condition, "c.\"DOC\"", child);
            var because = $"{statement} over {name}";
            if (kind == "DELETE")
            {
                var container = _client!.GetDatabase(DatabaseName).GetContainer(name);
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"DELETE FROM \"COSMOS\".\"{name}\" AS c WHERE {where}";
                    var changed = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

                    (await Held(container)).Should().Equal(documents.Select(d => JsonNode.Parse(d)!["id"]!.GetValue<string>()).Except(expected.Rows!).Order(StringComparer.Ordinal),
                        because + " removes the documents Calcite's plan selects and keeps every other one");
                    changed.Should().Be(expected.Rows!.Count, because);
                }
                finally
                {
                    await Seed(container, documents, TestContext.Current.CancellationToken);
                }
            }
            else
            {
                var answered = Run(connection, (kind == "COUNT" ? "SELECT COUNT(*)" : "SELECT c.\"id\"") + $" FROM \"COSMOS\".\"{name}\" AS c WHERE {where}");
                answered.Raised.Should().BeNull(because);
                answered.Rows.Should().Equal(expected.Rows, because);
            }
        }

    }

}
