using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Measurements;
using Apache.Calcite.Data;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// A <c>DELETE</c> that names one partition, on an account that empties a partition in one request, removes what
    /// Calcite's own plan selects over the same documents and nothing else, whatever it asks beside the key, and fails where
    /// that plan fails.
    /// </summary>
    /// <remarks>
    /// The emulator allows the request; an Azure account does only where Azure Support enabled it, so against one these hold of
    /// the ordinary delete.
    /// </remarks>
    public class CosmosPartitionDeleteTests : IClassFixture<CosmosPartitionDeleteTests.Fixture>
    {

        /// <summary>
        /// Seeds the containers once, before the first test, and drops them after the last.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await ClassInitialize();

            public ValueTask DisposeAsync() { ClassCleanup(); return default; }

        }

        /// <summary>
        /// The containers, each partitioned by <c>k</c>: one whose <c>k</c> ties the texts of <c>p</c> and <c>q</c>, which no
        /// <c>TRIM</c> of two characters reads, and one whose <c>body</c> is a number's text in some documents only.
        /// </summary>
        static readonly IReadOnlyDictionary<string, (string Schema, string[] Documents)> Containers = new Dictionary<string, (string, string[])>
        {
            ["tied"] = ("""
                { "type": "object", "required": ["k", "p", "q"],
                  "properties": { "k": { "enum": ["a", "b"] }, "p": { "enum": ["12", "true"] }, "q": { "enum": ["12", "true"] } },
                  "oneOf": [ { "properties": { "k": { "const": "a" }, "p": { "const": "12" }, "q": { "const": "true" } } },
                             { "properties": { "k": { "const": "b" }, "p": { "const": "true" }, "q": { "const": "12" } } } ] }
                """,
                [
                    """{"id":"d0","k":"a","p":"12","q":"true"}""",
                    """{"id":"d1","k":"b","p":"true","q":"12"}""",
                    """{"id":"d2","k":"a","p":"12","q":"true"}""",
                    """{"id":"d3","k":"b","p":"true","q":"12"}""",
                ]),
            ["tagged"] = ("""
                { "type": "object", "required": ["k", "kind", "body"],
                  "properties": { "k": { "enum": ["a", "b"] }, "kind": { "enum": ["A", "B"] }, "body": { "type": "string" }, "label": { "type": "string" },
                                  "tags": { "type": "array", "items": { "type": "string" } } } }
                """,
                [
                    """{"id":"d0","k":"a","kind":"A","body":"1","label":"old","tags":["new","old"]}""",
                    """{"id":"d1","k":"a","kind":"B","body":"2","label":"old","tags":["new"]}""",
                    """{"id":"d2","k":"a","kind":"B","body":"abc"}""",
                    """{"id":"d3","k":"b","kind":"A","body":"1","label":"old","tags":["old"]}""",
                    """{"id":"d4","k":"b","kind":"B","body":"abc"}""",
                ]),
        };

        /// <summary>
        /// What is asked beside <c>k = 'a'</c>, <c>{d}</c> the document, and whether Calcite decorrelates it, as the connection
        /// the README opens does.
        /// </summary>
        public static TheoryData<string, string, bool> Beside => new()
        {
            { "tied", "", true },
            { "tied", " AND (TRIM(BOTH 'ab' FROM JSON_VALUE({d}, '$.p')) = 'c' OR JSON_VALUE({d}, '$.q') <> 'zz')", true },
            { "tied", " AND (JSON_VALUE({d}, '$.q') <> 'zz' OR TRIM(BOTH 'ab' FROM JSON_VALUE({d}, '$.p')) = 'c')", true },
            { "tied", " AND NOT (TRIM(BOTH 'ab' FROM JSON_VALUE({d}, '$.p')) = 'c' AND JSON_VALUE({d}, '$.q') = 'zz')", true },
            { "tied", " AND CASE WHEN JSON_VALUE({d}, '$.q') <> 'zz' THEN TRUE ELSE TRIM(BOTH 'ab' FROM JSON_VALUE({d}, '$.p')) = 'c' END", true },
            { "tagged", "", true },
            { "tagged", " AND JSON_VALUE({d}, '$.kind') <> 'C'", true },
            { "tagged", " AND NOT (CAST(JSON_VALUE({d}, '$.body') AS INTEGER) = 1 AND JSON_VALUE({d}, '$.kind') = 'C')", true },
            { "tagged", " AND JSON_VALUE({d}, '$.label') IN (SELECT t.v FROM UNNEST(JSON_QUERY({d}, '$.tags' RETURNING VARCHAR ARRAY)) AS t(v))", true },
            { "tagged", " AND EXISTS (SELECT 1 FROM UNNEST(JSON_QUERY({d}, '$.tags' RETURNING VARCHAR ARRAY)) AS t(v) WHERE t.v = 'old')", true },
            { "tagged", " AND EXISTS (SELECT 1 FROM UNNEST(JSON_QUERY({d}, '$.tags' RETURNING VARCHAR ARRAY)) AS t(v) WHERE t.v = 'old')", false },
        };

        static string Endpoint => CosmosEmulator.Endpoint!;
        static string Key => CosmosEmulator.Key!;

        static bool IsEmulator => CosmosEmulator.IsEmulator;

        static string DatabaseName => CosmosEmulator.DatabaseName("partition_delete");

        static CosmosClient? _client;
        static Database? _made;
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

                // On an account the name is the framework's alone, so what a run killed part-way left goes first.
                try { await client.GetDatabase(DatabaseName).DeleteAsync(cancellationToken: cts.Token); } catch (CosmosException) { }
                var database = (await client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;
                _made = database;

                foreach (var (name, (_, documents)) in Containers)
                {
                    await database.CreateContainerIfNotExistsAsync(new ContainerProperties(name, "/k"), cancellationToken: cts.Token);
                    await Seed(database.GetContainer(name), documents, cts.Token);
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
                using var written = await container.UpsertItemStreamAsync(stream, new PartitionKey(Property(json, "k")), cancellationToken: cancellationToken);
                written.EnsureSuccessStatusCode();
            }
        }

        static void ClassCleanup()
        {
            // The database the class made, half made among them: none where it reached no service.
            try { _made?.DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }

            _client?.Dispose();
            _client = null;
            _made = null;
        }

        static void RequireService()
        {
            if (_client is null)
                Assert.Skip("These need a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));
        }

        /// <summary>Every container, declared its schema.</summary>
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
                "containers": [ {{string.Join(", ", Containers.Select(c => $$"""{ "name": "{{c.Key}}", "schema": {{c.Value.Schema}} }"""))}} ],
                "connectionMode": "gateway"
              }
            }
          ]
        }
        """;

        static string Property(string document, string name) => JsonNode.Parse(document)![name]!.GetValue<string>();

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

        /// <summary>The ids Calcite's own plan of a <c>DELETE</c> selects over documents, or the exception it raised.</summary>
        static (List<string> Selected, Exception? Raised) Calcite(DbConnection calcite, string[] documents, string beside)
        {
            var table = MaterialisedTable.Of(documents).AddTo(calcite);
            var selected = new List<string>();
            try
            {
                using var command = calcite.CreateCommand();
                command.CommandText = $"SELECT JSON_VALUE(c.\"d\", '$.id') FROM \"{table}\" AS c WHERE JSON_VALUE(c.\"d\", '$.k') = 'a'" + beside.Replace("{d}", "c.\"d\"", StringComparison.Ordinal);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    selected.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);

                return (selected, null);
            }
            catch (Exception e)
            {
                return ([], e);
            }
        }

        /// <summary>
        /// The release empties the partition asked for, in the one request the adapter probes for, and no other: where one no
        /// longer does, every delete below goes document by document and holds nothing of the request.
        /// </summary>
        [Fact]
        public async Task TheEmulatorEmptiesOnePartitionInOneRequest()
        {
            RequireService();
            if (CosmosEmulator.ServiceTarget != CosmosServiceTarget.Emulator)
                Assert.Skip("An Azure account allows the request only where Azure Support enabled it.");

            var container = _client!.GetDatabase(DatabaseName).GetContainer("tied");
            var executor = new CosmosQueryExecutor(container);
            (await executor.SupportsPartitionDeleteAsync(TestContext.Current.CancellationToken)).Should().BeTrue("the emulator allows the request, as EN20261123 and EN20261202 were measured to");
            (await Held(container)).Should().Equal(["d0", "d1", "d2", "d3"], "the probe deletes nothing");

            try
            {
                (await executor.DeletePartitionAsync(new PartitionKey("a"), TestContext.Current.CancellationToken)).Should().BeTrue();
                (await Held(container)).Should().Equal("d1", "d3");
            }
            finally
            {
                await Seed(container, Containers["tied"].Documents, TestContext.Current.CancellationToken);
            }
        }

        /// <summary>
        /// A <c>DELETE</c> of a partition removes the documents Calcite's own plan selects and counts them; where that plan
        /// fails it fails as that plan does, and every document the plan does not select by itself is still held, the other
        /// partition's among them.
        /// </summary>
        [Theory]
        [MemberData(nameof(Beside))]
        public async Task ADeleteOfAPartitionRemovesWhatCalcitesPlanSelects(string name, string beside, bool decorrelate)
        {
            RequireService();

            var documents = Containers[name].Documents;
            using var calcite = MaterialisedTable.Open();
            var expected = Calcite(calcite, documents, beside);

            var settings = new CalciteConnectionStringBuilder { Model = "inline:" + Model, CaseSensitive = true };
            if (decorrelate == false)
                settings.ForceDecorrelate = false;

            await using var connection = new CalciteConnection(settings.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await TestReasoning.Ready(connection, "COSMOS", name);

            var container = _client!.GetDatabase(DatabaseName).GetContainer(name);
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"DELETE FROM \"COSMOS\".\"{name}\" AS c WHERE c.\"$.k\" = 'a'" + beside.Replace("{d}", "c.\"DOC\"", StringComparison.Ordinal);
                if (expected.Raised is null)
                {
                    var changed = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    (await Held(container)).Should().Equal(documents.Select(d => Property(d, "id")).Except(expected.Selected),
                        "the documents Calcite's plan selects are removed and every other one kept");
                    changed.Should().Be(expected.Selected.Count);
                }
                else
                {
                    var run = async () => await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    var raised = await Record.ExceptionAsync(run);
                    (await Held(container)).Should().Contain(documents.Where(d => Calcite(calcite, [d], beside).Selected.Count == 0).Select(d => Property(d, "id")),
                        "a document Calcite's plan fails on, or does not select, is kept");
                    raised.Should().NotBeNull("Calcite's plan fails with {0}", expected.Raised.GetBaseException().Message);
                    raised!.GetBaseException().GetType().Should().Be(expected.Raised.GetBaseException().GetType());
                }
            }
            finally
            {
                await Seed(container, documents, TestContext.Current.CancellationToken);
            }
        }

    }

}
