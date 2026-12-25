using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;
using FluentAssertions.Execution;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What a statement selects is read back as Calcite holds it: a <c>JSON_QUERY</c>'s fragment is the text Calcite's own
    /// writes, selected or compared, joined, ordered and computed over in process. Service-gated, in a database of its own,
    /// since these documents would change what the shared seed's statements answer.
    /// </summary>
    public class ReadBackServiceTests(ReadBackServiceTests.Fixture service) : IClassFixture<ReadBackServiceTests.Fixture>
    {

        /// <summary>The documents of <c>fragments</c>: an <c>id</c>, the <c>o</c> it is written with, and the text Calcite reads it as.</summary>
        static readonly (string Id, string Written, string Read)[] Fragments =
        [
            ("accented", """{"t":"é"}""", """{"t":"é"}"""),
            ("plain", """{"t":"z"}""", """{"t":"z"}"""),
            ("html", """{"t":"é","u":"<>&"}""", """{"t":"é","u":"<>&"}"""),
            ("apostrophe", """{"t":"it's"}""", """{"t":"it's"}"""),
            ("plus", """{"t":"a+b"}""", """{"t":"a+b"}"""),
            ("quoted", """{"t":"say \"x\""}""", """{"t":"say \"x\""}"""),
            ("face", """{"t":"😀"}""", """{"t":"😀"}"""),
            ("small", """{"n":0.0001}""", """{"n":1.0E-4}"""),
            ("large", """{"n":10000000.5}""", """{"n":1.00000005E7}"""),
            ("exponent", """{"n":1e30}""", """{"n":1.0E30}"""),
            ("array", """[1, 2 ,{"x":null}]""", """[1,2,{"x":null}]"""),
        ];

        /// <summary>The statements asked of the fragments, <c>{T}</c> the table, <c>{D}</c> the document and <c>{O}</c> the <c>JSON_QUERY</c>.</summary>
        static readonly string[] Statements =
        [
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\", {O} AS \"q\" FROM {T} AS c",
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\" FROM {T} AS c WHERE {O} = '{\"t\":\"é\"}'",
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\" FROM {T} AS c WHERE {O} <> '{\"t\":\"é\"}'",
            "SELECT v.\"k\" FROM (VALUES ('{\"t\":\"é\"}', 'joined')) AS v(\"f\", \"k\") JOIN (SELECT {O} AS \"o\" FROM {T} AS c) AS p ON v.\"f\" = p.\"o\"",
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\" FROM {T} AS c WHERE JSON_VALUE({D}, '$.id') IN ('accented', 'plain') ORDER BY {O} FETCH FIRST 1 ROWS ONLY",
            "SELECT MIN({O}) AS \"q\" FROM {T} AS c WHERE JSON_VALUE({D}, '$.id') IN ('accented', 'plain')",
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\", CHAR_LENGTH({O}) AS \"n\" FROM {T} AS c",
            "SELECT JSON_VALUE({D}, '$.id') AS \"i\", JSON_OBJECT('o': {O}) AS \"d\" FROM {T} AS c",
        ];

        /// <summary>
        /// Each statement over the fragments sends the fragment as a column and answers, under either target, the rows
        /// Calcite's own plan answers over the documents' text; and the fragments selected are the texts stated.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure)]
        [InlineData(CosmosServiceTarget.Emulator)]
        public void AFragmentReadsAsTheTextCalcitesOwnPlanWritesUnderEitherTarget(CosmosServiceTarget target)
        {
            RequireService();

            var sent = new List<string>();
            using var source = Open(new RecordingExecutor(new CosmosQueryExecutor(service.Fragments!), sent), target);
            using var adapter = source.OpenConnection();
            using var calcite = MaterialisedTable.Open();
            var oracle = MaterialisedTable.Of(Rows(adapter, "SELECT c.\"DOC\" FROM \"items\" AS c")).AddTo(calcite);

            // Every statement that parts is named, not the first alone.
            using var every = new AssertionScope();
            foreach (var sql in Statements)
            {
                sent.Clear();
                var answered = Rows(adapter, Over(sql, "items", "DOC"));
                answered.Should().Equal(Rows(calcite, Over(sql, oracle, "d")), "Calcite's own plan answers so: {0}", sql);
                sent.Should().ContainSingle(text => text.Contains("(IS_OBJECT(c.o) OR IS_ARRAY(c.o) ? c.o : null)"), "the fragment is a column of its own: {0}", sql);
            }

            Rows(adapter, Over(Statements[0], "items", "DOC")).Should().Equal(Fragments.Select(f => f.Id + ", " + f.Read).Order(StringComparer.Ordinal), "each fragment is the text stated");
        }

        /// <summary>A statement over a table and its document column.</summary>
        static string Over(string sql, string table, string document) => sql
            .Replace("{O}", "JSON_QUERY({D}, '$.o')", StringComparison.Ordinal)
            .Replace("{D}", $"c.\"{document}\"", StringComparison.Ordinal)
            .Replace("{T}", $"\"{table}\"", StringComparison.Ordinal);

        void RequireService()
        {
            if (service.Unavailable is not null)
                Assert.Skip($"This needs a service, and {CosmosEmulator.Endpoint} is none. " + service.Unavailable);
        }

        /// <summary>A connection over a container as the table <c>items</c>, its service the target's.</summary>
        static DbDataSource Open(ICosmosQueryExecutor executor, CosmosServiceTarget target)
        {
            var table = new CosmosTable(TestReasoning.Bind(new CosmosContainerMetadata("items", ["/category"])).WithServiceTarget(target), executor);
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            };

            return new CalciteDataSourceBuilder(builder.ConnectionString).ConfigureRootSchema(root => root.add("items", table)).Build();
        }

        /// <summary>The rows a statement answers, each its columns' text, in ordinal order.</summary>
        static List<string> Rows(DbConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
                rows.Add(string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));

            rows.Sort(StringComparer.Ordinal);
            return rows;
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

        /// <summary>A database of its own, holding the fragments' container.</summary>
        public sealed class Fixture : CosmosEvalServiceTests.Fixture
        {

            public Fixture() : base("read_back") { }

            /// <summary>The container of <see cref="ReadBackServiceTests.Fragments"/>.</summary>
            internal Container? Fragments { get; private set; }

            protected override async Task Seed(Database database, CancellationToken token)
            {
                Fragments = await Write(database, "fragments", ReadBackServiceTests.Fragments.Select(f => ($$"""{"id":"{{f.Id}}","category":"c","o":{{f.Written}}}""", new PartitionKey("c"))), token);
            }

            static async Task<Container> Write(Database database, string name, IEnumerable<(string Json, PartitionKey Key)> documents, CancellationToken token)
            {
                var container = (await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name, "/category"), cancellationToken: token)).Container;
                foreach (var (json, key) in documents)
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    using var written = (await container.UpsertItemStreamAsync(stream, key, cancellationToken: token)).EnsureSuccessStatusCode();
                }

                return container;
            }

        }

    }

}
