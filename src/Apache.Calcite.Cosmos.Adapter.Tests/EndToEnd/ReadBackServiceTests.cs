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
    /// writes, selected or compared, joined, ordered and computed over in process, and a <c>VARIANT</c>'s box rounds as the
    /// connection's type system does. Service-gated, in a database of its own, since these documents would change what the
    /// shared seed's statements answer.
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
            ("nested", """{"it's":{"z":0.0001,"é":["a+b",1.50]},"a":1}""", """{"it's":{"z":1.0E-4,"é":["a+b",1.5]},"a":1}"""),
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

        /// <summary>
        /// A partition key of 2.5 and one of 2.1, selected and cast to a whole number, are 2 as Calcite's type system rounds,
        /// toward zero, and 3 through a connection whose type system rounds up.
        /// </summary>
        /// <remarks>
        /// The values are stated: Calcite's own plan reads the column with this reader too, so a differential proves nothing.
        /// </remarks>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, false, 2)]
        [InlineData(CosmosServiceTarget.Azure, true, 3)]
        [InlineData(CosmosServiceTarget.Emulator, false, 2)]
        [InlineData(CosmosServiceTarget.Emulator, true, 3)]
        public void AVariantCastToAWholeNumberRoundsAsTheConnectionsTypeSystemDoes(CosmosServiceTarget target, bool up, int whole)
        {
            RequireService();

            using var source = Open(new CosmosQueryExecutor(service.Boxes!), target, up);
            using var connection = source.OpenConnection();

            Rows(connection, "SELECT c.\"id\", CAST(c.\"$.category\" AS BIGINT) FROM \"items\" AS c").Should().Equal($"half, {whole}", $"tenth, {whole}");
        }

        /// <summary>
        /// A <c>DELETE</c> on that cast removes the documents Calcite cuts to the number asked, and keeps every other.
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure)]
        [InlineData(CosmosServiceTarget.Emulator)]
        public async Task ADeleteOnAVariantCastToAWholeNumberDeletesWhatCalciteWould(CosmosServiceTarget target)
        {
            RequireService();

            using var source = Open(new CosmosQueryExecutor(service.Boxes!), target);
            using var connection = source.OpenConnection();
            using var delete = connection.CreateCommand();

            try
            {
                delete.CommandText = "DELETE FROM \"items\" AS c WHERE CAST(c.\"$.category\" AS BIGINT) = 3";
                (await delete.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).Should().Be(0);
                Rows(connection, "SELECT c.\"id\" FROM \"items\" AS c").Should().Equal("half", "tenth");

                delete.CommandText = "DELETE FROM \"items\" AS c WHERE CAST(c.\"$.category\" AS BIGINT) = 2";
                (await delete.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).Should().Be(2);
                Rows(connection, "SELECT c.\"id\" FROM \"items\" AS c").Should().BeEmpty();
            }
            finally
            {
                await Fixture.Write(service.Boxes!, Fixture.BoxDocuments, TestContext.Current.CancellationToken);
            }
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

        /// <summary>
        /// A connection over a container as the table <c>items</c>, its service the target's, and its type system, where
        /// <paramref name="up"/> says so, one that rounds up.
        /// </summary>
        static DbDataSource Open(ICosmosQueryExecutor executor, CosmosServiceTarget target, bool up = false)
        {
            var table = new CosmosTable(TestReasoning.Bind(new CosmosContainerMetadata("items", ["/category"])).WithServiceTarget(target), executor);
            var builder = new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
            };

            if (up)
                builder.TypeSystem = typeof(RoundingUpTypeSystem).AssemblyQualifiedName;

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

        /// <summary>A database of its own, holding the fragments' container and the boxes'.</summary>
        public sealed class Fixture : CosmosEvalServiceTests.Fixture
        {

            public Fixture() : base("read_back") { }

            /// <summary>The container of <see cref="ReadBackServiceTests.Fragments"/>.</summary>
            internal Container? Fragments { get; private set; }

            /// <summary>The container of <see cref="BoxDocuments"/>.</summary>
            internal Container? Boxes { get; private set; }

            /// <summary>Two documents whose partition key is a number with a fraction, which the adapter reads as a <c>VARIANT</c>.</summary>
            internal static readonly (string Json, PartitionKey Key)[] BoxDocuments =
            [
                ("""{"id":"half","category":2.5}""", new PartitionKey(2.5)),
                ("""{"id":"tenth","category":2.1}""", new PartitionKey(2.1)),
            ];

            protected override async Task Seed(Database database, CancellationToken token)
            {
                Fragments = (await database.CreateContainerIfNotExistsAsync(new ContainerProperties("fragments", "/category"), cancellationToken: token)).Container;
                await Write(Fragments, ReadBackServiceTests.Fragments.Select(f => ($$"""{"id":"{{f.Id}}","category":"c","o":{{f.Written}}}""", new PartitionKey("c"))), token);

                Boxes = (await database.CreateContainerIfNotExistsAsync(new ContainerProperties("boxes", "/category"), cancellationToken: token)).Container;
                await Write(Boxes, BoxDocuments, token);
            }

            internal static async Task Write(Container container, IEnumerable<(string Json, PartitionKey Key)> documents, CancellationToken token)
            {
                foreach (var (json, key) in documents)
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    using var written = (await container.UpsertItemStreamAsync(stream, key, cancellationToken: token)).EnsureSuccessStatusCode();
                }
            }

        }

    }

}
