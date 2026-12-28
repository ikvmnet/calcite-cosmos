using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Data;
using Apache.Calcite.Extensions.Runtime;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Rel
{

    /// <summary>
    /// Which aggregate calls <see cref="CosmosAggregate"/> sends, planned end to end through a connection.
    /// </summary>
    public class CosmosAggregateTests
    {

        /// <summary>The libraries that give the boolean aggregates the standard table does not.</summary>
        const string Libraries = "postgresql,bigquery,snowflake";

        /// <summary>A container declaring <c>b</c> a boolean and <c>g</c> a string, so that an extreme of <c>b</c> is proved.</summary>
        const string Schema = """{ "type": "object", "required": ["g"], "properties": { "b": { "type": "boolean" }, "g": { "type": "string" } } }""";

        const string B = """JSON_VALUE(c."DOC", '$.b' RETURNING BOOLEAN)""";

        const string G = """JSON_VALUE(c."DOC", '$.g')""";

        /// <summary>
        /// The boolean aggregates are computed in process, grouped or not and beneath a roll-up, and never sent as the
        /// service's <c>MIN</c> or <c>MAX</c>. <c>EVERY</c> and <c>SOME</c>, and the libraries' <c>BOOL_AND</c>,
        /// <c>BOOL_OR</c>, <c>BOOLAND_AGG</c>, <c>BOOLOR_AGG</c>, <c>LOGICAL_AND</c> and <c>LOGICAL_OR</c>, are of
        /// <c>MIN</c>'s and <c>MAX</c>'s kinds, and Calcite computes each as the <c>MIN</c> or <c>MAX</c> of the boolean,
        /// but the aggregate rule admits a call by its operator and does not read them as those two yet. <c>MIN</c> and
        /// <c>MAX</c> of the same path are still sent, as the control.
        /// </summary>
        [Fact]
        public void ABooleanAggregateIsNotPushedAsMinOrMax()
        {
            foreach (var aggregate in new[] { "EVERY", "SOME", "BOOL_AND", "BOOL_OR", "BOOLAND_AGG", "BOOLOR_AGG", "LOGICAL_AND", "LOGICAL_OR" })
            {
                foreach (var sql in new[]
                {
                    $"""SELECT {aggregate}({B}) AS "v" FROM "items" AS c""",
                    $"""SELECT {G} AS "g", {aggregate}({B}) AS "v" FROM "items" AS c GROUP BY {G}""",
                    $"""SELECT {G} AS "g", {aggregate}({B}) AS "v" FROM "items" AS c GROUP BY ROLLUP({G})""",
                })
                {
                    var sent = Sent(sql);
                    sent.Should().ContainSingle(sql);
                    sent[0].Should().NotContain("MIN(", sql).And.NotContain("MAX(", sql).And.NotContain("GROUP BY", sql).And.Contain("c.b", sql);
                }
            }

            Sent($"""SELECT MIN({B}) AS "v" FROM "items" AS c""").Should().Equal("""SELECT MIN(c.b) AS "v" FROM items c""");
            Sent($"""SELECT {G} AS "g", MAX({B}) AS "v" FROM "items" AS c GROUP BY {G}""").Should().ContainSingle().Which.Should().Contain("MAX(c.b)").And.Contain("GROUP BY");
        }

        /// <summary>What a statement sends, planned and run through a connection naming the libraries, over no documents.</summary>
        static List<string> Sent(string sql)
        {
            var sent = new List<string>();
            var container = TestReasoning.Bind(new CosmosContainerMetadata("items", ["/category"]))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(Schema)!));
            var table = new CosmosTable(container, new RecordingExecutor(sent));

            using var source = new CalciteDataSourceBuilder(new CalciteConnectionStringBuilder
            {
                Model = "inline:{\"version\":\"1.0\",\"defaultSchema\":\"adhoc\",\"schemas\":[{\"name\":\"adhoc\"}]}",
                Schema = "adhoc",
                CaseSensitive = true,
                Fun = Libraries,
            }.ConnectionString)
                .ConfigureRootSchema(root => root.add("items", table))
                .Build();
            using var connection = source.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using (var reader = command.ExecuteReader())
                while (reader.Read())
                    continue;

            return sent;
        }

        sealed class RecordingExecutor(List<string> sent) : ICosmosQueryExecutor
        {

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                lock (sent)
                    sent.Add(query.Sql);

                return new(Infrastructure.ListCursor.Documents([]));
            }

        }

    }

}
