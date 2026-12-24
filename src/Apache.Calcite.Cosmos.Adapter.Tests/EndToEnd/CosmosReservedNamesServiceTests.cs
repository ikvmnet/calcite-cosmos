using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Cosmos.Adapter.Tests.Sql;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.schema;
using org.apache.calcite.schema.impl;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// A member's or a container's name that the service might read as a word of its own is written so that the service reads
    /// it as a name, and what the adapter answers over such names is what Calcite's own plan answers. Service-gated, in a
    /// database of its own.
    /// </summary>
    public sealed class CosmosReservedNamesServiceTests : IClassFixture<CosmosReservedNamesServiceTests.Fixture>
    {

        /// <summary>The names asked, each document holding twenty-five.</summary>
        static readonly IReadOnlyList<string[]> Asked = [.. CosmosReservedNames.Candidates.Chunk(25)];

        /// <summary>The places a name is read from in one statement, beside the condition and the <c>ORDER BY</c> it is written in too.</summary>
        static readonly string[] Places = ["held", "root", "beneath", "element", "inElement"];

        /// <summary>The documents of a container whose members are named by reserved words, among them <c>items</c>, which <c>my.items</c> reads as a path.</summary>
        static readonly string[] Documents =
        [
            """{"id":"1","category":"a","o":{"true":"x","end":"b","on":["p","q"],"rank":{"NaN":"n1"}},"items":[1]}""",
            """{"id":"2","category":"a","o":{"true":"y","end":"c","on":["r"],"rank":{"NaN":"n2"}},"items":[1,2]}""",
            """{"id":"3","category":"b","o":{"true":"x","end":"a","on":[],"rank":{}},"items":[]}""",
            """{"id":"4","category":"b","o":{"true":"x","end":"d","on":["p"],"rank":{"NaN":"n4"}}}""",
        ];

        /// <summary>What a container of <see cref="Documents"/> declares, so that each statement below is sent whole.</summary>
        const string Schema = """
            { "type": "object", "required": ["o"], "properties": { "o": { "type": "object", "required": ["true", "end", "on"], "properties": {
                "true": { "enum": ["x", "y"] }, "end": { "enum": ["a", "b", "c", "d"] }, "on": { "type": "array", "items": { "enum": ["p", "q", "r"] } } } } } }
            """;

        /// <summary>The view the statements read as <c>{V}</c>.</summary>
        const string View = "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", JSON_VALUE(c.{D}, '$.o.true') AS \"true\", JSON_VALUE(c.{D}, '$.o.end') AS \"end\" FROM {T} AS c";

        readonly Fixture _service;

        public CosmosReservedNamesServiceTests(Fixture service) => _service = service;

        /// <summary>
        /// Each name, written by the adapter under either target in one statement as the container, selected, compared,
        /// ordered by, beneath another member and above one, as a traversal's array and in its element, answers what the
        /// name in brackets answers. A name the adapter writes bare is asked bare, so that a word a release comes to reserve
        /// fails here by name.
        /// </summary>
        [Fact]
        public async Task EveryNameIsWrittenSoThatTheServiceReadsIt()
        {
            RequireService();

            var bracketed = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var n = 0; n < Asked.Count; n++)
            {
                var members = Asked[n].Select(name =>
                    $$"""
                    "{{name}}": { "held": c["held"]["{{name}}"], "root": c["{{name}}"], "beneath": c["above"]["{{name}}"]["beneath"], "element": c["arrays"]["{{name}}"][0], "inElement": c["elements"][0]["{{name}}"] }
                    """);
                var row = (await _service.Rows(n, new CosmosQuery($"SELECT VALUE {{ {string.Join(", ", members)} }} FROM ROOT c", []))).Single();
                foreach (var name in Asked[n])
                    bracketed.Add(name, Read(row.GetProperty(name)));
            }

            var wrong = new ConcurrentBag<string>();
            var statements = Asked.SelectMany((names, n) => names.SelectMany(name =>
                new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator }.Select(target => Sent(target, name)).DistinctBy(q => q.Sql).Select(query => (n, name, query))));
            await Parallel.ForEachAsync(statements, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (asked, _) =>
            {
                string answered;
                try { answered = string.Join("; ", (await _service.Rows(asked.n, asked.query)).Select(Read)); }
                catch (Exception e) { answered = "raises " + e.GetBaseException().Message; }

                if (answered != bracketed[asked.name])
                    wrong.Add($"{asked.name}: {asked.query.Sql}: {answered}, where in brackets it is {bracketed[asked.name]}");
            });

            bracketed.Should().HaveCount(CosmosReservedNames.Candidates.Count).And.NotContain(b => b.Value.Contains("absent", StringComparison.Ordinal));
            wrong.Order(StringComparer.Ordinal).Should().BeEmpty();
        }

        /// <summary>
        /// Of the words the adapter writes in brackets, in each of their forms, the emulator refuses after a dot the ones
        /// recorded and no other: what EN20261123 and EN20261202 refuse.
        /// </summary>
        [Fact]
        public async Task TheEmulatorRefusesTheRecordedNamesAfterADot()
        {
            RequireService();
            if (CosmosEmulator.ServiceTarget != CosmosServiceTarget.Emulator)
                Assert.Skip("What Azure refuses is not recorded.");

            var refused = new ConcurrentBag<string>();
            await Parallel.ForEachAsync(CosmosReservedNames.Reserved.SelectMany(CosmosReservedNames.Forms).Distinct(), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (name, token) =>
            {
                var query = new CosmosQuery($"SELECT VALUE c.held.{name} FROM c", []);
                using var feed = _service.Container!.GetItemQueryStreamIterator(query.Sql, requestOptions: CosmosQueryExecutor.CreateRequestOptions(query, null));
                using var response = await feed.ReadNextAsync(token);
                if (response.StatusCode == HttpStatusCode.BadRequest)
                    refused.Add(name);
                else
                    response.EnsureSuccessStatusCode();
            });

            refused.Should().BeEquivalentTo(CosmosReservedNames.Refused);
        }

        /// <summary>
        /// A condition, a column, an <c>ORDER BY</c>, a traversal and a grouping over members named by reserved words, and a
        /// view's columns of such names, answer through a connection under either target what Calcite's own plan answers over
        /// the same documents' text, and each is sent, the name in brackets.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure)]
        [InlineData(CosmosServiceTarget.Emulator)]
        public void MembersNamedByReservedWordsAnswerAsCalcitesOwnPlan(CosmosServiceTarget target)
        {
            RequireService();

            (string Sql, string Sent)[] statements =
            [
                ("SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE JSON_VALUE(c.{D}, '$.o.true') = 'x'", "c.o[\"true\"] = @p0"),
                ("SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", JSON_VALUE(c.{D}, '$.o.end') AS \"end\", JSON_VALUE(c.{D}, '$.o.rank.NaN') AS \"NaN\" FROM {T} AS c", "c.o[\"rank\"][\"NaN\"]"),
                ("SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c ORDER BY JSON_VALUE(c.{D}, '$.o.end')", "ORDER BY c.o[\"end\"] ASC"),
                ("SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", u.t FROM {T} AS c, UNNEST(JSON_QUERY(c.{D}, '$.o.on' RETURNING VARCHAR ARRAY)) AS u(t) WHERE u.t = 'p'", "JOIN t0 IN c.o[\"on\"] WHERE (t0 = @p0)"),
                ("SELECT JSON_VALUE(c.{D}, '$.o.true') AS \"k\", COUNT(*) AS \"n\" FROM {T} AS c GROUP BY JSON_VALUE(c.{D}, '$.o.true')", "GROUP BY (IS_PRIMITIVE(c.o[\"true\"])"),
                ("SELECT v.\"i\", v.\"true\" FROM {V} AS v WHERE v.\"end\" <> 'a' ORDER BY v.\"end\" DESC", "ORDER BY c.o[\"end\"] DESC"),
            ];

            var sent = new List<string>();
            Disagreements("items", target, statements.Select(s => s.Sql), sent).Should().BeEmpty();
            foreach (var (sql, text) in statements)
                sent.Should().Contain(s => s.Contains(text, StringComparison.Ordinal), sql);
        }

        /// <summary>
        /// A container named by a reserved word, or by a name with a hyphen or a dot, is read through a connection under
        /// either target as Calcite's own plan reads the same documents: <c>my.items</c> written as it is would read each
        /// document's <c>items</c> in its place.
        /// </summary>
        [Theory]
        [InlineData("end", CosmosServiceTarget.Azure)]
        [InlineData("end", CosmosServiceTarget.Emulator)]
        [InlineData("my-items", CosmosServiceTarget.Azure)]
        [InlineData("my-items", CosmosServiceTarget.Emulator)]
        [InlineData("my.items", CosmosServiceTarget.Azure)]
        [InlineData("my.items", CosmosServiceTarget.Emulator)]
        public void AContainerNamedByAReservedWordAHyphenOrADotAnswersAsCalcitesOwnPlan(string container, CosmosServiceTarget target)
        {
            RequireService();

            var sent = new List<string>();
            Disagreements(container, target,
            [
                "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c",
                "SELECT COUNT(*) AS \"n\" FROM {T} AS c",
                "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\" FROM {T} AS c WHERE JSON_VALUE(c.{D}, '$.o.true') = 'x' ORDER BY JSON_VALUE(c.{D}, '$.o.end')",
                "SELECT JSON_VALUE(c.{D}, '$.id') AS \"i\", u.t FROM {T} AS c, UNNEST(JSON_QUERY(c.{D}, '$.o.on' RETURNING VARCHAR ARRAY)) AS u(t) WHERE u.t = 'p'",
            ], sent).Should().BeEmpty();
            sent.Should().NotBeEmpty().And.OnlyContain(s => s.Contains(" FROM ROOT c", StringComparison.Ordinal));
        }

        void RequireService()
        {
            if (_service.Unavailable is not null)
                Assert.Skip("This needs a service. " + _service.Unavailable);
        }

        /// <summary>The statement the adapter's writers make of a name in every place, as for a container of that name.</summary>
        static CosmosQuery Sent(CosmosServiceTarget target, string name)
        {
            var parameters = new CosmosParameterList();
            var root = CosmosPath.Root(CosmosImplementor.DefaultRootAlias);
            var held = root.Property("held").Property(name).ToString();
            var query = new CosmosQueryBuilder(name, root.Alias) { StoresSpelled = CosmosRendering.StoresSpelled(target) };
            query.AddUnnest("t0", root.Property("arrays").Property(name).ToString());
            query.AddUnnest("t1", root.Property("elements").ToString());
            query.SelectProperty("held", held);
            query.SelectProperty("root", root.Property(name).ToString());
            query.SelectProperty("beneath", root.Property("above").Property(name).Property("beneath").ToString());
            query.SelectProperty("element", CosmosPath.Root("t0").ToString());
            query.SelectProperty("inElement", CosmosPath.Root("t1").Property(name).ToString());
            query.Where = $"({held} = {parameters.Add("held " + name)})";
            query.AddOrderBy(held, descending: false);
            return new CosmosQuery(query.Build(), parameters.Parameters);
        }

        /// <summary>What a row holds in each place.</summary>
        static string Read(JsonElement row) => string.Join(", ", Places.Select(p => p + " " + (row.TryGetProperty(p, out var value) ? value.GetRawText() : "absent")));

        /// <summary>
        /// Each statement through a connection over a container of <see cref="Documents"/> declared as <see cref="Schema"/>,
        /// and through Calcite's own plan over the documents' text: where the two answer otherwise.
        /// </summary>
        List<string> Disagreements(string name, CosmosServiceTarget target, IEnumerable<string> statements, List<string> sent)
        {
            var metadata = TestReasoning.Bind(new CosmosContainerMetadata(name, ["/category"]).WithFacts(JsonSchemaFacts.ReadFrom(JsonNode.Parse(Schema)!)));
            var table = new CosmosTable(metadata.WithServiceTarget(target), new RecordingExecutor(new CosmosQueryExecutor(_service.Named[name]), sent));

            // Two connections of one connection string share a root, so each side's view is of a name of its own.
            using var calcite = MaterialisedTable.Open("all");
            var oracle = MaterialisedTable.Of(Documents).AddTo(calcite);
            AddView((SchemaPlus)((CalciteConnection)calcite).RootSchema, "v" + oracle, Over(View, oracle, "d"));

            using var source = new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder { CaseSensitive = true, Fun = "all" }.ConnectionString)
                .ConfigureRootSchema(root =>
                {
                    root.add(name, table);
                    AddView(root, "v" + name, Over(View, name, "DOC"));
                })
                .Build();
            using var adapter = source.OpenConnection();

            var wrong = new List<string>();
            foreach (var sql in statements)
            {
                var ordered = sql.Contains("ORDER BY", StringComparison.Ordinal);
                var (answered, expected) = (Outcome(adapter, Over(sql, name, "DOC"), ordered), Outcome(calcite, Over(sql, oracle, "d"), ordered));
                TestContext.Current.TestOutputHelper?.WriteLine($"{Over(sql, name, "DOC")}: {answered} / Calcite {expected}");
                if (answered != expected || expected.StartsWith("raises", StringComparison.Ordinal))
                    wrong.Add($"{Over(sql, name, "DOC")}: {answered} where Calcite answers {expected}");
            }

            sent.ForEach(s => TestContext.Current.TestOutputHelper?.WriteLine("sent " + s));
            return wrong;
        }

        /// <summary>A statement over a table, its document's column and the view over it.</summary>
        static string Over(string sql, string table, string document) => sql
            .Replace("{T}", $"\"{table}\"", StringComparison.Ordinal)
            .Replace("{D}", $"\"{document}\"", StringComparison.Ordinal)
            .Replace("{V}", $"\"v{table}\"", StringComparison.Ordinal);

        static void AddView(SchemaPlus root, string name, string sql) => root.add(name, ViewTable.viewMacro(root, sql, new java.util.ArrayList(), null, java.lang.Boolean.FALSE));

        /// <summary>The rows a statement answers, in its order where it has one, or the innermost exception it raises.</summary>
        static string Outcome(DbConnection connection, string sql, bool ordered)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read())
                    rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));

                return "[" + string.Join("; ", ordered ? rows : rows.Order(StringComparer.Ordinal)) + "]";
            }
            catch (Exception e)
            {
                return "raises " + e.GetBaseException().GetType().Name + " " + e.GetBaseException().Message;
            }
        }

        /// <summary>An executor that keeps the text of each request it passes on.</summary>
        sealed class RecordingExecutor(ICosmosQueryExecutor inner, List<string> sent) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                lock (sent)
                    sent.Add(query.Sql);

                return inner.OpenAsync(query, partitionKey, cancellationToken);
            }

        }

        /// <summary>A database of its own, with the asked names' documents in one container, each under a partition of its own, and a container of <see cref="Documents"/> for each name read through a connection.</summary>
        public sealed class Fixture : CosmosEvalServiceTests.Fixture
        {

            public Fixture() : base("reserved_names") { }

            /// <summary>The containers read through a connection, by name.</summary>
            internal Dictionary<string, Container> Named { get; } = [];

            protected override async Task Seed(Database database, CancellationToken token)
            {
                await base.Seed(database, token);
                foreach (var (names, n) in Asked.Select((names, n) => (names, n)))
                {
                    var document = new JsonObject
                    {
                        ["id"] = Partition(n),
                        ["pk"] = Partition(n),
                        ["held"] = Members(names, name => "held " + name),
                        ["above"] = Members(names, name => new JsonObject { ["beneath"] = "beneath " + name }),
                        ["arrays"] = Members(names, name => new JsonArray("element of " + name)),
                        ["elements"] = new JsonArray(Members(names, name => "in an element " + name)),
                    };
                    foreach (var name in names)
                        document.Add(name, "root " + name);

                    await Write(Container!, document.ToJsonString(), Partition(n), token);
                }

                foreach (var name in new[] { "items", "end", "my-items", "my.items" })
                {
                    var container = (await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name, "/category"), cancellationToken: token)).Container;
                    foreach (var document in Documents)
                        await Write(container, document, JsonNode.Parse(document)!["category"]!.GetValue<string>(), token);

                    Named.Add(name, container);
                }
            }

            /// <summary>The rows a statement returns from the document of the <paramref name="n"/>th of <see cref="Asked"/>, through the adapter's executor.</summary>
            internal async Task<IReadOnlyList<JsonElement>> Rows(int n, CosmosQuery query) =>
                await ListCursor.CollectAsync(await new CosmosQueryExecutor(Container!).OpenAsync(query, new PartitionKey(Partition(n))));

            static string Partition(int n) => "names" + n.ToString(CultureInfo.InvariantCulture);

            static JsonObject Members(string[] names, Func<string, JsonNode> value) => new(names.Select(name => KeyValuePair.Create(name, (JsonNode?)value(name))));

            static async Task Write(Container container, string document, string key, CancellationToken token)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
                using var written = (await container.UpsertItemStreamAsync(stream, new PartitionKey(key), cancellationToken: token)).EnsureSuccessStatusCode();
            }

        }

    }

}
