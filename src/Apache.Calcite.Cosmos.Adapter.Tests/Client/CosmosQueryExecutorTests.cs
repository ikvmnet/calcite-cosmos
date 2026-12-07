using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using org.apache.calcite.sql.type;
using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.Client
{

    /// <summary>
    /// Executes generated statements against a live Cosmos DB emulator.
    /// </summary>
    /// <remarks>
    /// One of the four classes requiring a service. <see cref="CosmosEmulator"/> finds one, or starts
    /// one where Docker is available and nothing is already listening; these report inconclusive only
    /// where it can do neither.
    /// </remarks>
    public partial class CosmosQueryExecutorTests : IClassFixture<CosmosQueryExecutorTests.Fixture>
    {

        /// <summary>
        /// The class's one-time setup and teardown. xUnit drives these through a fixture the
        /// class asks for rather than through static hooks the framework calls by attribute.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await ClassInitialize();

            public ValueTask DisposeAsync() { ClassCleanup(); return default; }

        }


        /// <summary>
        /// The account to run against — a real one where the environment names it, otherwise the
        /// emulator.
        /// </summary>
        /// <remarks>
        /// The emulator does not implement everything the service does; full text search is the case
        /// that prompted this. Point <c>COSMOS_TEST_ENDPOINT</c> and <c>COSMOS_TEST_KEY</c> at an account
        /// to verify against the real thing, and the checks the emulator reports inconclusive will
        /// either pass or fail properly.
        /// </remarks>
        static string Endpoint => CosmosEmulator.Endpoint!;

        static string Key => CosmosEmulator.Key!;

        static bool IsEmulator => CosmosEmulator.IsEmulator;

        /// <summary>
        /// The database these tests build, named per target framework.
        /// </summary>
        /// <remarks>
        /// Per framework because the fixture deletes and recreates its container, and a plain
        /// <c>dotnet test</c> runs every target framework at once against whatever account is
        /// configured. Sharing one database across them means one host dropping the container out from
        /// under another host's query — which fails as a wrong answer somewhere unrelated rather than
        /// as a collision. The container keeps its name, since statements are written against it.
        /// </remarks>
        static readonly string DatabaseName = "calcite_cosmos_tests_" +
            System.Text.RegularExpressions.Regex.Replace(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, "[^A-Za-z0-9]", "_");

        static CosmosClient? _client;
        static Container? _container;

        static async Task ClassInitialize()
        {
            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                RequestTimeout = TimeSpan.FromSeconds(IsEmulator ? 5 : 30),
                MaxRetryAttemptsOnRateLimitedRequests = 0,
            };

            if (IsEmulator)
            {
                // Both are here to make the emulator usable and neither belongs on a real account: one
                // pins every request to the single endpoint it advertises, the other accepts its
                // self-signed certificate.
                options.LimitToEndpoint = true;
                options.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            try
            {
                // Bounded so that a run with no emulator skips promptly rather than stalling every
                // job in the CI matrix.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(IsEmulator ? 10 : 120));
                var client = new CosmosClient(Endpoint, Key, options);

                var database = (await client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;

                var properties = new ContainerProperties("products", "/category");
                properties.IndexingPolicy.CompositeIndexes.Add(new System.Collections.ObjectModel.Collection<CompositePath>
                {
                    new CompositePath { Path = "/name", Order = CompositePathSortOrder.Ascending },
                    new CompositePath { Path = "/price", Order = CompositePathSortOrder.Ascending },
                });

                // Full text search needs a policy naming the searchable paths and an index over them.
                // Without both, FULLTEXTCONTAINS and ORDER BY RANK are rejected outright — which is how
                // they were first measured here, and the rejection says nothing about the statement.
                properties.FullTextPolicy = new FullTextPolicy
                {
                    DefaultLanguage = "en-US",
                    FullTextPaths = new System.Collections.ObjectModel.Collection<FullTextPath>
                    {
                        new FullTextPath { Path = "/name", Language = "en-US" },
                    },
                };
                properties.IndexingPolicy.FullTextIndexes.Add(new FullTextIndexPath { Path = "/name" });

                try { await database.GetContainer("products").DeleteContainerAsync(cancellationToken: cts.Token); } catch (CosmosException) { }
                var container = (await database.CreateContainerIfNotExistsAsync(properties, cancellationToken: cts.Token)).Container;

                foreach (var json in new[]
                {
                    """{"id":"1","category":"bikes","name":"Trail Blazer","price":120,"tags":["outdoor","steel"]}""",
                    """{"id":"2","category":"bikes","name":"Road Runner","price":340}""",
                    """{"id":"3","category":"shoes","name":"Sprint","price":80,"metadata":{"sku":"S-1"}}""",
                    """{"id":"4","category":"shoes","name":"Marathon"}""",
                })
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    using var doc = JsonDocument.Parse(json);
                    await container.CreateItemStreamAsync(stream, new PartitionKey(doc.RootElement.GetProperty("category").GetString()), cancellationToken: cts.Token);
                }

                _client = client;
                _container = container;
            }
            catch (Exception)
            {
                _client = null;
                _container = null;
            }
        }

        static void ClassCleanup()
        {
            // Dropped rather than left behind: the name carries the framework version, so leaving them
            // accumulates a database per SDK the suite was ever run under — on a real account that is
            // billed storage nobody remembers creating.
            try { _client?.GetDatabase(DatabaseName).DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }

            _client?.Dispose();
            _client = null;
            _container = null;
        }

        static Container Container()
        {
            if (_container is null)
                Assert.Skip("No Cosmos DB account reachable at " + Endpoint);

            return _container!;
        }

        /// <summary>
        /// Takes a document away again when the test that wrote it ends, however it ends.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The container this class seeds is shared by every test in it, and three of them count what
        /// it holds — <c>IdentityQueryReturnsEveryDocument</c> asserts four documents,
        /// <c>IsNullTranslationMatchesAbsentProperties</c> and <c>GroupByRunsAgainstTheService</c>
        /// read across all of them. Two other tests write a document of their own to have something
        /// with every JSON type in it. So the counting tests are right only while the writing tests
        /// have not run yet.
        /// </para>
        /// <para>
        /// <b>Nothing ever promised that order.</b> MSTest happened to give it and xUnit gives the
        /// other one, which is how this surfaced — three failures against a container holding six
        /// documents where the seed puts four. Removing the document is the fix rather than pinning
        /// the order, because the order was never the thing being tested.
        /// </para>
        /// <para>
        /// <c>await using</c> at statement level, so the removal runs at the end of the method with
        /// no <c>try</c>/<c>finally</c> around a test body, and runs on the failing path too — which
        /// matters most, a failed assertion being exactly when the leftover would go on to fail
        /// something unrelated.
        /// </para>
        /// </remarks>
        /// <param name="id">The document's id.</param>
        /// <param name="partition">Its partition key.</param>
        /// <returns>A handle that deletes the document when disposed.</returns>
        static IAsyncDisposable RemovedWhenTheTestEnds(string id, string partition) => new Removal(id, partition);

        /// <summary>
        /// The handle <see cref="RemovedWhenTheTestEnds"/> hands out.
        /// </summary>
        sealed class Removal(string id, string partition) : IAsyncDisposable
        {

            public async ValueTask DisposeAsync()
            {
                // A document the test never managed to write is not an error to clean up after.
                try
                {
                    await Container().DeleteItemStreamAsync(id, new PartitionKey(partition));
                }
                catch (CosmosException)
                {
                }
            }

        }

        static async Task<List<JsonElement>> Execute(CosmosQuery query, PartitionKey? partitionKey = null)
        {
            var executor = new CosmosQueryExecutor(Container());

            return await ListCursor.CollectAsync(await executor.OpenAsync(query, partitionKey));
        }

        static CosmosQueryBuilder Builder() => new("products", "c");

        static CosmosQuery Query(CosmosQueryBuilder builder, CosmosParameterList? parameters = null) =>
            new(builder.Build(), (parameters ?? new CosmosParameterList()).Parameters);

        // ── Generated statements actually run ─────────────────────────────────────

        [Fact]
        public async Task IdentityQueryReturnsEveryDocument()
        {
            var results = await Execute(Query(Builder()));
            results.Should().HaveCount(4);
        }

        [Fact]
        public async Task ValueProjectionIsUnwrapped()
        {
            var builder = Builder();
            builder.SelectValue("c.name");

            var results = await Execute(Query(builder));

            results.Select(x => x.GetString()).Should().BeEquivalentTo("Trail Blazer", "Road Runner", "Sprint", "Marathon");
        }

        [Fact]
        public async Task PropertyProjectionProducesObjects()
        {
            var builder = Builder();
            builder.SelectProperty("n", "c.name");
            builder.SelectProperty("p", "c.price");
            builder.Where = "c.category = \"shoes\"";

            var results = await Execute(Query(builder));

            results.Should().HaveCount(2);
            results.Should().Contain(x => x.GetProperty("n").GetString() == "Sprint" && x.GetProperty("p").GetInt32() == 80);
        }

        [Fact]
        public async Task BoundParametersAreSent()
        {
            var parameters = new CosmosParameterList();
            var builder = Builder();
            builder.SelectValue("c.id");
            builder.Where = $"c.price > {parameters.Add(100)}";

            var results = await Execute(Query(builder, parameters));

            results.Select(x => x.GetString()).Should().BeEquivalentTo("1", "2");
        }

        /// <remarks>
        /// Confirms against the service that the emitted form matches both an absent property and
        /// one present with a null value, which <c>= null</c> would not.
        /// </remarks>
        [Fact]
        public async Task IsNullTranslationMatchesAbsentProperties()
        {
            var builder = Builder();
            builder.SelectValue("c.id");
            builder.Where = "(NOT IS_DEFINED(c.price) OR IS_NULL(c.price))";

            var results = await Execute(Query(builder));

            // Document 4 has no price at all.
            results.Select(x => x.GetString()).Should().BeEquivalentTo("4");
        }

        [Fact]
        public async Task OrderByAndOffsetLimitRun()
        {
            var builder = Builder();
            builder.SelectValue("c.name");
            builder.Where = "IS_DEFINED(c.price)";
            builder.AddOrderBy("c.price", descending: false);
            builder.Offset = 1;
            builder.Fetch = 1;

            var results = await Execute(Query(builder));

            results.Select(x => x.GetString()).Should().Equal("Trail Blazer");
        }

        [Fact]
        public async Task UnnestRendersAndRuns()
        {
            var builder = Builder();
            builder.AddUnnest("t", "c.tags");
            builder.SelectValue("t");

            var results = await Execute(Query(builder));

            results.Select(x => x.GetString()).Should().BeEquivalentTo("outdoor", "steel");
        }

        [Fact]
        public async Task NestedPathProjectionRuns()
        {
            var builder = Builder();
            builder.SelectValue("c.metadata.sku");

            var results = await Execute(Query(builder));

            // Only one document has metadata; the rest project to undefined and are omitted.
            results.Select(x => x.GetString()).Should().BeEquivalentTo("S-1");
        }

        /// <remarks>
        /// The executor uses a partition key the predicate pinned without being told to, so a
        /// query naming its partition key is single-partition automatically.
        /// </remarks>
        [Fact]
        public async Task RecoveredPartitionKeyIsAppliedWithoutBeingPassed()
        {
            var parameters = new CosmosParameterList();
            var builder = Builder();
            builder.SelectValue("c.id");
            builder.Where = $"c.category = {parameters.Add("shoes")}";

            var query = new CosmosQuery(builder.Build(), parameters.Parameters, new object?[] { "shoes" });
            var results = await Execute(query);

            results.Select(x => x.GetString()).Should().BeEquivalentTo("3", "4");
        }

        [Fact]
        public async Task PartitionKeyRestrictsExecutionToOnePartition()
        {
            var builder = Builder();
            builder.SelectValue("c.id");

            var results = await Execute(Query(builder), new PartitionKey("shoes"));

            results.Select(x => x.GetString()).Should().BeEquivalentTo("3", "4");
        }

        [Fact]
        public async Task GroupByRunsAgainstTheService()
        {
            var builder = Builder();
            builder.FlatProjection = true;
            builder.SelectProperty("category", "c.category");
            builder.SelectProperty("n", "COUNT(1)");
            builder.AddGroupBy("c.category");

            var results = await Execute(Query(builder));

            results.Should().HaveCount(2);
            results.Should().Contain(x => x.GetProperty("category").GetString() == "bikes" && x.GetProperty("n").GetInt32() == 2);
            results.Should().Contain(x => x.GetProperty("category").GetString() == "shoes" && x.GetProperty("n").GetInt32() == 2);
        }

        /// <remarks>
        /// The measurement the aggregate pushdown rules are built on: Cosmos counts a JSON null
        /// where SQL excludes it, so <c>COUNT(x)</c> over a nullable column disagrees with SQL.
        /// </remarks>
        [Fact]
        public async Task CountOfAColumnCountsNullsUnlikeSql()
        {
            var builder = Builder();
            builder.SelectValue("COUNT(c.price)");

            var results = await Execute(Query(builder));

            // Three of the four documents carry a price; the fourth omits it entirely.
            results.Should().ContainSingle().Which.GetInt32().Should().Be(3);
        }

        /// <remarks>
        /// The batch point read end to end: two of the ids exist in the partition, one does not, and
        /// the missing one is simply absent from the result — the answer the query this stands in
        /// for would have given.
        /// </remarks>
        [Fact]
        public async Task ABatchOfPointReadsReturnsTheDocumentsThatExist()
        {
            var query = new CosmosQuery(
                "SELECT * FROM products c WHERE c.\"$.category\" = @p0 AND c.id IN (@p1, @p2, @p3)",
                new[] { new CosmosParameter("@p0", "bikes"), new CosmosParameter("@p1", "1"), new CosmosParameter("@p2", "2"), new CosmosParameter("@p3", "missing") },
                PartitionKeyValues: new object?[] { "bikes" },
                PartitionKeyIsComplete: true,
                PointReadIds: new[] { "1", "2", "missing" });

            var results = await Execute(query);

            results.Select(x => x.GetProperty("id").GetString()).Should().BeEquivalentTo("1", "2");

            // What arrives is documents, not a projection: the service properties are present, which
            // is what the converter's document row builder depends on.
            results.Should().OnlyContain(x => x.GetProperty("_ts").ValueKind == JsonValueKind.Number);
        }

        /// <remarks>
        /// The measurement the <c>LIKE</c> translation is built on: Cosmos reads a bracket in the
        /// pattern as a character range, where SQL <c>LIKE</c> matches the brackets literally —
        /// so a pattern containing one must not be pushed.
        /// </remarks>
        [Fact]
        public async Task LikeReadsABracketAsACharacterRange()
        {
            var builder = Builder();
            builder.SelectValue("c.name");
            builder.Where = "c.name LIKE \"[SM]print\"";

            var results = await Execute(Query(builder));

            // "Sprint" matches the range [SM] followed by "print"; a literal reading of the
            // brackets would match nothing.
            results.Select(x => x.GetString()).Should().BeEquivalentTo("Sprint");
        }

        [Fact]
        public async Task StartsWithMatchesThePrefix()
        {
            var builder = Builder();
            builder.SelectValue("c.name");
            builder.Where = "STARTSWITH(c.name, \"Trail\")";

            var results = await Execute(Query(builder));

            results.Select(x => x.GetString()).Should().BeEquivalentTo("Trail Blazer");
        }

        // ── Every emitted form must actually run ──────────────────────────────────

        /// <summary>
        /// Executes one statement of every shape <see cref="CosmosQueryBuilder"/> can produce.
        /// </summary>
        /// <remarks>
        /// The planner tests assert what is generated; only the service can say whether it is
        /// accepted. The aggregate-in-an-object-constructor rejection was invisible to every other
        /// layer, so each emitted form is exercised here rather than assumed valid.
        /// </remarks>
        [Fact]
        public async Task EveryEmittedFormIsAcceptedByTheService()
        {
            var cases = new (string Label, Action<CosmosQueryBuilder> Configure)[]
            {
                ("identity", _ => { }),
                ("value scalar", b => b.SelectValue("c.name")),
                ("object projection", b => { b.SelectProperty("a", "c.id"); b.SelectProperty("b", "c.name"); }),
                ("distinct value", b => { b.Distinct = true; b.SelectValue("c.category"); }),
                ("distinct object", b => { b.Distinct = true; b.SelectProperty("a", "c.category"); }),
                ("top value", b => { b.Top = 2; b.SelectValue("c.id"); }),
                ("distinct top value", b => { b.Distinct = true; b.Top = 2; b.SelectValue("c.category"); }),
                // The combination GROUP BY cannot have, and the reason DISTINCT is worth emitting
                // at all rather than left to the aggregate that already renders one.
                ("distinct with order by", b => { b.Distinct = true; b.SelectValue("c.category"); b.AddOrderBy("c.category", false); }),
                ("distinct object with order by", b => { b.Distinct = true; b.SelectProperty("a", "c.category"); b.AddOrderBy("c.category", false); }),
                ("where", b => b.Where = "c.category = \"bikes\""),
                ("order by", b => b.AddOrderBy("c.id", false)),
                ("order by descending", b => b.AddOrderBy("c.id", true)),
                ("offset limit with order by", b => { b.AddOrderBy("c.id", false); b.Offset = 1; b.Fetch = 2; }),
                ("offset limit without order by", b => { b.Offset = 1; b.Fetch = 2; }),
                ("limit only", b => b.Fetch = 2),
                ("group by flat", b =>
                {
                    b.FlatProjection = true;
                    b.SelectProperty("category", "c.category");
                    b.SelectProperty("n", "COUNT(1)");
                    b.AddGroupBy("c.category");
                }),
                ("group by without aggregate", b =>
                {
                    b.FlatProjection = true;
                    b.SelectProperty("category", "c.category");
                    b.AddGroupBy("c.category");
                }),
                ("group by with where", b =>
                {
                    b.FlatProjection = true;
                    b.SelectProperty("category", "c.category");
                    b.SelectProperty("n", "COUNT(1)");
                    b.AddGroupBy("c.category");
                    b.Where = "c.category = \"bikes\"";
                }),
                ("unnest", b => { b.AddUnnest("t0", "c.tags"); b.SelectValue("t0"); }),
                ("unnest with filter", b => { b.AddUnnest("t0", "c.tags"); b.SelectValue("t0"); b.Where = "t0 = \"steel\""; }),
                ("unnest ordered by root", b => { b.AddUnnest("t0", "c.tags"); b.SelectValue("t0"); b.AddOrderBy("c.id", false); }),
                ("nested path projection", b => b.SelectValue("c.metadata.sku")),
                ("bracketed property", b => b.SelectValue("c[\"name\"]")),
                ("is-null predicate", b => b.Where = "(NOT IS_DEFINED(c.price) OR IS_NULL(c.price))"),
                ("startswith", b => b.Where = "STARTSWITH(c.name, \"Trail\")"),
                ("like", b => b.Where = "c.name LIKE \"%unner\""),

                // The scalar functions mapped without a service to check them against would be
                // guesses; every emitted form runs here.
                ("left", b => b.SelectValue("LEFT(c.name, 3)")),
                ("right", b => b.SelectValue("RIGHT(c.name, 3)")),
                ("reverse", b => b.SelectValue("REVERSE(c.name)")),
                ("replicate", b => b.SelectValue("REPLICATE(c.name, 2)")),
                ("regexmatch", b => b.Where = "REGEXMATCH(c.name, \"^Tr\")"),
                ("regexmatch with modifiers", b => b.Where = "REGEXMATCH(c.name, \"^tr\", \"i\")"),
                ("array_slice", b => b.SelectValue("ARRAY_SLICE(c.tags, 0, 1)")),
                ("array_concat", b => b.SelectValue("ARRAY_CONCAT(c.tags, c.tags)")),
                ("setintersect", b => b.SelectValue("SETINTERSECT(c.tags, c.tags)")),
                ("setunion", b => b.SelectValue("SETUNION(c.tags, c.tags)")),
                ("tostring", b => b.SelectValue("ToString(c.price)")),
                ("stringtonumber", b => b.SelectValue("StringToNumber(\"42\")")),
                ("stringtoobject", b => b.SelectValue("StringToObject(\"{\\\"a\\\":1}\")")),
                ("stringtoarray", b => b.SelectValue("StringToArray(\"[1,2]\")")),
                ("stringtoboolean", b => b.SelectValue("StringToBoolean(\"true\")")),
                ("objecttoarray", b => b.SelectValue("ObjectToArray(c.metadata)")),

                // Scalar functions, in the exact forms the translator emits.
                ("upper", b => b.SelectValue("UPPER(c.name)")),
                ("length", b => b.SelectValue("LENGTH(c.name)")),
                ("concat", b => b.SelectValue("CONCAT(c.name, c.category)")),
                ("replace", b => b.SelectValue("REPLACE(c.name, \"a\", \"b\")")),
                ("substring shifted", b => b.SelectValue("SUBSTRING(c.name, (1 - 1), 3)")),
                ("position via index_of", b => b.SelectValue("(INDEX_OF(c.name, \"a\") + 1)")),
                ("ceiling", b => b.SelectValue("CEILING(c.price)")),
                ("floor", b => b.SelectValue("FLOOR(c.price)")),
                ("natural log", b => b.SelectValue("LOG(c.price)")),
                ("log10", b => b.SelectValue("LOG10(c.price)")),
                ("power", b => b.SelectValue("POWER(c.price, 2)")),
                ("sign and abs", b => b.SelectValue("SIGN(ABS(c.price))")),
                ("round", b => b.SelectValue("ROUND(c.price)")),
                ("sqrt", b => b.SelectValue("SQRT(c.price)")),
                ("function in predicate", b => b.Where = "UPPER(c.category) = \"BIKES\""),

                // Trigonometry and the rest of the numeric set.
                ("sin", b => b.SelectValue("SIN(c.price)")),
                ("cos", b => b.SelectValue("COS(c.price)")),
                ("tan", b => b.SelectValue("TAN(c.price)")),
                ("cot", b => b.SelectValue("COT(c.price)")),
                // In domain, so that this list stays a list of forms the service accepts. What happens
                // outside a domain is measured separately, by OutOfDomainArithmeticFailsTheQuery.
                ("asin", b => b.SelectValue("ASIN(0.5)")),
                ("acos", b => b.SelectValue("ACOS(0.5)")),
                ("atan", b => b.SelectValue("ATAN(c.price)")),
                ("atn2", b => b.SelectValue("ATN2(c.price, c.price)")),
                ("degrees", b => b.SelectValue("DEGREES(c.price)")),
                ("radians", b => b.SelectValue("RADIANS(c.price)")),
                ("pi", b => b.SelectValue("PI()")),
                ("trunc", b => b.SelectValue("TRUNC(c.price)")),

                // Collections.
                ("array_length", b => b.SelectValue("ARRAY_LENGTH(c.tags)")),
                ("array_contains", b => b.Where = "ARRAY_CONTAINS(c.tags, \"steel\")"),

                // Trim, whose specification picks the function.
                ("trim", b => b.SelectValue("TRIM(c.name)")),
                ("ltrim", b => b.SelectValue("LTRIM(c.name)")),
                ("rtrim", b => b.SelectValue("RTRIM(c.name)")),

                // Type checking.
                ("is_array", b => b.SelectValue("IS_ARRAY(c.tags)")),
                ("is_bool", b => b.SelectValue("IS_BOOL(c.name)")),
                ("is_defined", b => b.SelectValue("IS_DEFINED(c.name)")),
                ("is_null", b => b.SelectValue("IS_NULL(c.name)")),
                ("is_number", b => b.SelectValue("IS_NUMBER(c.price)")),
                ("is_object", b => b.SelectValue("IS_OBJECT(c.metadata)")),
                ("is_primitive", b => b.SelectValue("IS_PRIMITIVE(c.name)")),
                ("is_string", b => b.SelectValue("IS_STRING(c.name)")),

            };

            var failures = new List<string>();

            foreach (var (label, configure) in cases)
            {
                var builder = Builder();
                configure(builder);

                var sql = builder.Build();

                try
                {
                    using var iterator = Container().GetItemQueryStreamIterator(new QueryDefinition(sql));
                    while (iterator.HasMoreResults)
                    {
                        using var response = await iterator.ReadNextAsync();
                        if (response.IsSuccessStatusCode == false)
                        {
                            // A rejection does not always carry a body, and reading a null one threw
                            // out of the loop and lost every other case's verdict along with it.
                            var body = "(no body)";
                            if (response.Content is not null)
                            {
                                using var reader = new StreamReader(response.Content);
                                body = (await reader.ReadToEndAsync()).Replace("\r", " ").Replace("\n", " ");
                            }

                            failures.Add($"{label}: [{sql}] -> {(int)response.StatusCode} {body}");
                            break;
                        }
                    }
                }
                catch (CosmosException e)
                {
                    failures.Add($"{label}: [{sql}] -> {e.Message.Split('\n')[0]}");
                }
            }

            // Joined rather than asserted as a collection: the collection form truncates its message
            // after a few entries, which reads exactly like "everything else passed" and is how two
            // wrong conclusions were drawn from this test before.
            string.Join("\n", failures).Should().BeEmpty();
        }

        /// <summary>
        /// Full text search, which this emulator does not appear to implement.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Inconclusive only where the service rejects every form and its own read of the container
        /// reports no full text policy or index, as the emulator's does: it discards both on create.
        /// The rejection is then evidence about the emulator and not about the syntax, which is the
        /// reference's verbatim. Anywhere else a rejected form fails.
        /// </para>
        /// <para>
        /// The day the emulator implements it, this starts passing and the forms are verified. Until
        /// then they are the one part of the translator that no service has confirmed.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task FullTextFormsAreAcceptedWhereTheEmulatorSupportsThem()
        {
            var cases = new (string Label, Action<CosmosQueryBuilder> Configure)[]
            {
                ("fulltextcontains", b => b.Where = "FULLTEXTCONTAINS(c.name, \"steel\")"),
                ("fulltextcontainsall", b => b.Where = "FULLTEXTCONTAINSALL(c.name, \"steel\", \"frame\")"),
                ("fulltextcontainsany", b => b.Where = "FULLTEXTCONTAINSANY(c.name, \"steel\", \"frame\")"),
                ("order by rank fulltextscore", b => { b.Top = 10; b.RankBy = "FULLTEXTSCORE(c.name, \"steel\")"; }),

                // The forms CosmosRank emits: a projection alongside the clause, and a fused score. The
                // score is never in the select list, which is the whole reason that node exists.
                ("rank with an object projection", b =>
                {
                    b.Top = 10;
                    b.SelectProperty("id", "c.id");
                    b.RankBy = "FULLTEXTSCORE(c.name, \"steel\")";
                }),
                ("rank by rrf", b =>
                {
                    b.Top = 10;
                    b.SelectProperty("id", "c.id");
                    b.RankBy = "RRF(FULLTEXTSCORE(c.name, \"steel\"), FULLTEXTSCORE(c.name, \"frame\"))";
                }),
            };

            var rejected = new List<string>();

            foreach (var (label, configure) in cases)
            {
                var builder = Builder();
                configure(builder);

                try
                {
                    using var iterator = Container().GetItemQueryStreamIterator(new QueryDefinition(builder.Build()));
                    while (iterator.HasMoreResults)
                    {
                        using var response = await iterator.ReadNextAsync();
                        if (response.IsSuccessStatusCode == false)
                        {
                            rejected.Add(label);
                            break;
                        }
                    }
                }
                catch (CosmosException)
                {
                    rejected.Add(label);
                }
            }

            if (rejected.Count == cases.Length && await ReadReportsFullText() == false)
                Assert.Skip("This service accepted none of " + string.Join(", ", rejected) + ", over a container whose own read reports no full text policy or index.");

            string.Join(", ", rejected).Should().BeEmpty("the service accepted some full text forms or reports the container's full text declaration, so the rest are genuine failures");
        }

        /// <summary>
        /// Measures what Cosmos does with arithmetic outside a function's domain.
        /// </summary>
        /// <remarks>
        /// <para>
        /// It fails the whole query rather than yielding undefined for the offending row. Calcite
        /// evaluates the same expressions as NaN, so pushing one down trades a row of NaN for a failed
        /// statement — over data the adapter cannot inspect first, a container having no schema to check
        /// a domain against.
        /// </para>
        /// <para>
        /// <b>This is not a reason to single any of them out.</b> <c>SQRT</c> behaves the same way and
        /// has always been pushed, so the adapter has already accepted the trade; <c>ASIN</c> and
        /// <c>ACOS</c> are pushed on the same terms rather than being excluded for a property they
        /// share with functions that are not. The behaviour is uniform across every function measured,
        /// so there is no per-function exception to carve out. Whether to keep pushing any of them is a
        /// decision, and this is the measurement it should be made against.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task OutOfDomainArithmeticFailsTheQuery()
        {
            var verdicts = new Dictionary<string, bool>();

            foreach (var expression in new[] { "ASIN(2)", "ACOS(2)", "SQRT(-1)", "LOG(0)" })
            {
                var accepted = true;

                try
                {
                    using var iterator = Container().GetItemQueryStreamIterator(new QueryDefinition($"SELECT VALUE {expression} FROM products c"));
                    while (iterator.HasMoreResults)
                    {
                        using var response = await iterator.ReadNextAsync();
                        if (response.IsSuccessStatusCode == false)
                        {
                            accepted = false;
                            break;
                        }
                    }
                }
                catch (CosmosException)
                {
                    accepted = false;
                }

                verdicts[expression] = accepted;
            }

            verdicts["ASIN(2)"].Should().BeFalse("an out-of-domain ASIN fails the query");
            verdicts["ACOS(2)"].Should().BeFalse("an out-of-domain ACOS fails the query");
            verdicts["SQRT(-1)"].Should().BeFalse("a negative SQRT fails the query, and SQRT has always been pushed");
            verdicts["LOG(0)"].Should().BeFalse("LOG(0) fails the query too, so the behaviour is uniform rather than per-function");
        }

        // ── Every JSON type survives the round trip ───────────────────────────────

        /// <summary>
        /// Reads a document holding every kind of JSON value back through the materializer.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The unit tests build a <see cref="JsonElement"/> by hand; this fetches one the service
        /// actually stored and returned, so the encoding on the wire is part of what is checked.
        /// </para>
        /// <para>
        /// Values are asserted as the Java boxes Calcite holds them in, not as CLR primitives. A CLR
        /// <see cref="int"/> in a row compiles and then fails at the first Calcite operator that casts,
        /// which is a long way from here, so the box is the thing worth pinning.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task EveryJsonTypeSurvivesTheRoundTrip()
        {
            const string id = "types-1";
            const string json = """
                {"id":"types-1","category":"types",
                 "str":"text","num":42,"frac":1.5,"neg":-7,"big":9007199254740991,
                 "yes":true,"no":false,"nothing":null,
                 "arr":[1,"two",true,null,{"k":"v"},[9]],
                 "obj":{"a":1,"b":{"c":"deep"},"d":[1,2]}}
                """;

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                await Container().UpsertItemStreamAsync(stream, new PartitionKey("types"));

            await using var removal = RemovedWhenTheTestEnds(id, "types");

            var parameters = new CosmosParameterList();
            var builder = Builder();
            builder.SelectValue("c");
            builder.Where = $"c.id = {parameters.Add(id)}";

            var results = await Execute(Query(builder, parameters));
            var document = results.Should().ContainSingle().Subject;

            // Read by JSON shape rather than by a declared type: the whole document, as it arrived.
            var map = CosmosJson.GetMap(document);

            map.get("str").Should().Be("text");
            map.get("yes").Should().Be(java.lang.Boolean.TRUE);
            map.get("no").Should().Be(java.lang.Boolean.FALSE);
            map.get("nothing").Should().BeNull();

            // A whole JSON number reads as a Long so an identifier or a count is not surfaced as 42.0;
            // one with a fractional part reads as a Double.
            map.get("num").Should().Be(java.lang.Long.valueOf(42L));
            map.get("neg").Should().Be(java.lang.Long.valueOf(-7L));
            map.get("big").Should().Be(java.lang.Long.valueOf(9007199254740991L));
            map.get("frac").Should().Be(java.lang.Double.valueOf(1.5d));

            var array = (java.util.List)map.get("arr");
            array.size().Should().Be(6);
            array.get(0).Should().Be(java.lang.Long.valueOf(1L));
            array.get(1).Should().Be("two");
            array.get(2).Should().Be(java.lang.Boolean.TRUE);
            array.get(3).Should().BeNull();
            ((java.util.Map)array.get(4)).get("k").Should().Be("v");
            ((java.util.List)array.get(5)).get(0).Should().Be(java.lang.Long.valueOf(9L));

            var obj = (java.util.Map)map.get("obj");
            obj.get("a").Should().Be(java.lang.Long.valueOf(1L));
            ((java.util.Map)obj.get("b")).get("c").Should().Be("deep");
            ((java.util.List)obj.get("d")).size().Should().Be(2);

            // Nesting is not truncated: the value goes as deep as the document does.
            ((java.util.Map)((java.util.Map)map.get("obj")).get("b")).get("c").Should().Be("deep");
        }

        /// <summary>
        /// Reads the same document through the declared SQL types rather than by JSON shape.
        /// </summary>
        /// <remarks>
        /// This is the path a promoted column takes: the plan says what the type is and the materializer
        /// reads it as that, refusing where the document disagrees rather than coercing.
        /// </remarks>
        [Fact]
        public async Task DeclaredTypesReadFromAStoredDocument()
        {
            const string json = """
                {"id":"types-2","category":"types","str":"text","num":42,"frac":1.5,"yes":true,
                 "arr":[1,2,3],"obj":{"a":1}}
                """;

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                await Container().UpsertItemStreamAsync(stream, new PartitionKey("types"));

            await using var removal = RemovedWhenTheTestEnds("types-2", "types");

            var parameters = new CosmosParameterList();
            var builder = Builder();
            builder.SelectValue("c");
            builder.Where = $"c.id = {parameters.Add("types-2")}";

            var row = (await Execute(Query(builder, parameters))).Should().ContainSingle().Subject;

            CosmosJson.GetProperty(row, "str", SqlTypeName.VARCHAR).Should().Be("text");
            CosmosJson.GetProperty(row, "num", SqlTypeName.INTEGER).Should().Be(java.lang.Integer.valueOf(42));
            CosmosJson.GetProperty(row, "num", SqlTypeName.BIGINT).Should().Be(java.lang.Long.valueOf(42L));
            CosmosJson.GetProperty(row, "frac", SqlTypeName.DOUBLE).Should().Be(java.lang.Double.valueOf(1.5d));
            CosmosJson.GetProperty(row, "frac", SqlTypeName.DECIMAL).ToString().Should().Be("1.5");
            CosmosJson.GetProperty(row, "yes", SqlTypeName.BOOLEAN).Should().Be(java.lang.Boolean.TRUE);
            ((java.util.List)CosmosJson.GetProperty(row, "arr", SqlTypeName.ARRAY)!).size().Should().Be(3);
            ((java.util.Map)CosmosJson.GetProperty(row, "obj", SqlTypeName.MAP)!).get("a").Should().Be(java.lang.Long.valueOf(1L));

            // Absent reads as SQL NULL, which is the only reading available: a container has no schema
            // that could have promised the property.
            CosmosJson.GetProperty(row, "missing", SqlTypeName.VARCHAR).Should().BeNull();

            // And a genuine disagreement is refused rather than coerced.
            var act = () => CosmosJson.GetProperty(row, "num", SqlTypeName.VARCHAR);
            act.Should().Throw<CosmosMaterializationException>();
        }

        // ── Point reads ───────────────────────────────────────────────────────────

        /// <remarks>
        /// The read returns the document, not the projection the statement would have constructed —
        /// which is the whole reason the converter builds a different row builder for this path.
        /// </remarks>
        [Fact]
        public async Task APointReadReturnsTheDocument()
        {
            var builder = Builder();
            builder.SelectProperty("id", "c.id");
            builder.Where = "c.id = \"1\" AND c.category = \"bikes\"";

            var query = new CosmosQuery(builder.Build(), new CosmosParameterList().Parameters, ["bikes"], null, "1", PartitionKeyIsComplete: true);
            var results = await Execute(query);

            var document = results.Should().ContainSingle().Subject;
            document.GetProperty("id").GetString().Should().Be("1");
            document.GetProperty("name").GetString().Should().Be("Trail Blazer");
        }

        /// <remarks>
        /// A missing document is an empty result rather than an error: the query this stands in for
        /// would have returned no rows, and a read answering "no such document" is that answer.
        /// </remarks>
        [Fact]
        public async Task APointReadOfAMissingDocumentReturnsNothing()
        {
            var builder = Builder();
            builder.Where = "c.id = \"nope\" AND c.category = \"bikes\"";

            var query = new CosmosQuery(builder.Build(), new CosmosParameterList().Parameters, ["bikes"], null, "nope", PartitionKeyIsComplete: true);

            (await Execute(query)).Should().BeEmpty();
        }

        /// <remarks>
        /// And it costs less, which is the point of the whole path: a point read is charged about 1 RU
        /// where the same fetch as a query is 2.3 at best.
        /// <para>
        /// The emulator reports a flat charge for both and so cannot tell them apart — but that is
        /// <em>detected</em> rather than assumed from the endpoint. An emulator that starts
        /// modelling request charges runs the assertion instead of skipping it, which is the whole
        /// point of not writing the gap into the test as a constant.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task APointReadCostsLessThanTheQuery()
        {
            var sql = "SELECT VALUE c FROM products c WHERE c.id = \"1\" AND c.category = \"bikes\"";
            var parameters = new CosmosParameterList().Parameters;

            double queryCharge = 0;
            using (var iterator = Container().GetItemQueryStreamIterator(new QueryDefinition(sql)))
            {
                while (iterator.HasMoreResults)
                {
                    using var response = await iterator.ReadNextAsync();
                    queryCharge += response.Headers.RequestCharge;
                }
            }

            using var read = await Container().ReadItemStreamAsync("1", new PartitionKey("bikes"));
            var readCharge = read.Headers.RequestCharge;

            // The gap itself, detected: an environment that charges the same for both is not
            // modelling request charges, and the comparison would be asserting a fiction.
            if (readCharge == queryCharge)
            {
                Assert.Skip(
                    $"This service reports a flat request charge — {readCharge} RU for both a point read and the equivalent query — so the two cannot be told apart here.");
            }

            readCharge.Should().BeLessThan(queryCharge,
                $"a point read ({readCharge} RU) should cost less than the equivalent query ({queryCharge} RU)");
        }

        // ── Statistics read back from the service ─────────────────────────────────

        /// <summary>
        /// Reads what the service reports about the container's size and spread.
        /// </summary>
        /// <remarks>
        /// The row count and size come from a semicolon-separated header, which is a format worth
        /// measuring rather than assuming. Inconclusive where the account does not report a count, so
        /// that what is being claimed stays visible; asked of it by the SDK alone, so that a reader that
        /// does not ask, or does not find the count, fails. That documents occupy space is asked where
        /// they come to the kilobytes it is reported in (<see cref="ASizeIsReadInKilobytes"/>).
        /// </remarks>
        [Fact]
        public async Task StatisticsAreReadFromTheContainer()
        {
            var usage = await ContainerUsage.ReadAsync(Container(), TestContext.Current.CancellationToken);
            if (ContainerUsage.DocumentsCount(usage) is null)
                Assert.Skip($"This account reports no document count for the container: {usage ?? "no resource usage"}.");

            var metadata = await CosmosContainerMetadataReader.ReadAsync(Container());
            metadata.Statistics.Should().NotBeNull($"the account reports the container's usage: {usage}");

            var statistics = metadata.Statistics!.Value;

            // At least one physical partition, whatever the container's spread. This one the service
            // answers immediately, because it is a fact about the container rather than its contents.
            statistics.PartitionCount.Should().BeGreaterThan(0);

            // The count is NOT asserted against the four documents seeded moments earlier. Measured:
            // the service reports 0 right after they are written, because the usage statistic is
            // computed in the background and lags. That is what a planner row count is allowed to be —
            // approximate and stale — and asserting the seeded count here would be asserting a promise
            // the service does not make.
            statistics.DocumentCount.Should().BeGreaterThanOrEqualTo(0);

            // And a count need not come with a size: the emulator from EN20261123 reports it in whole kilobytes,
            // rounded down, and four documents this small come to none.
            statistics.DocumentSizeInBytes.Should().BeGreaterThanOrEqualTo(0);
        }

        /// <summary>
        /// What a container's documents occupy is read in the kilobytes it is reported in, and the
        /// planner's average is of those bytes.
        /// </summary>
        /// <remarks>
        /// Over a container of its own, whose documents come to kilobytes as the fixture's do not.
        /// Asserted to a factor of two, since what a document occupies is the service's to say.
        /// Inconclusive where the service reports no documents, as Azure does just after a write,
        /// its count being computed in the background, and as the emulator's releases before EN20261123
        /// do whatever a container holds; asked of it by the SDK alone, so that a reader that does not
        /// ask, or does not find the count, fails.
        /// </remarks>
        [Fact]
        public async Task ASizeIsReadInKilobytes()
        {
            const int Count = 4;
            const int Characters = 4096;

            var cancellation = TestContext.Current.CancellationToken;
            var sized = (await Container().Database.CreateContainerIfNotExistsAsync(new ContainerProperties("sized", "/category"), cancellationToken: cancellation)).Container;

            try
            {
                for (var i = 0; i < Count; i++)
                {
                    var json = $$"""{"id":"{{i}}","category":"a","text":"{{new string('x', Characters)}}"}""";
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    using var response = await sized.UpsertItemStreamAsync(stream, new PartitionKey("a"), cancellationToken: cancellation);
                    response.EnsureSuccessStatusCode();
                }

                var usage = await ContainerUsage.ReadAsync(sized, cancellation);
                if (ContainerUsage.DocumentsCount(usage) is not > 0)
                    Assert.Skip($"This service reports no documents in a container {Count} were just written to: {usage ?? "no resource usage"}.");

                var statistics = await CosmosContainerMetadataReader.ReadStatisticsAsync(sized, cancellation);
                statistics.Should().NotBeNull($"the service reports the container's usage: {usage}");
                statistics!.Value.DocumentCount.Should().BeGreaterThan(0, $"the service counts the container's documents: {usage}");

                statistics.Value.AverageDocumentSizeInBytes.Should().BeInRange(Characters / 2, Characters * 2,
                    $"each document holds {Characters} characters, and the size is reported in kilobytes: {statistics}");
            }
            finally
            {
                try { await sized.DeleteContainerAsync(); } catch (CosmosException) { }
            }
        }

        // ── Metadata read back from the service ───────────────────────────────────

        /// <remarks>
        /// The composite indexes are held to the container's own read by the SDK alone, which reports
        /// the fixture's one on Azure and on the emulator from EN20261019, and none on EN20260907,
        /// which discards it on create.
        /// </remarks>
        [Fact]
        public async Task MetadataReaderReadsTheLiveContainerDefinition()
        {
            var metadata = await CosmosContainerMetadataReader.ReadAsync(Container());

            metadata.Name.Should().Be("products");
            metadata.PartitionKeyPaths.Should().Equal("/category");

            static string Spell(IEnumerable<(string Path, bool Descending)> paths) => string.Join(", ", paths.Select(p => p.Path + (p.Descending ? " DESC" : " ASC")));

            var read = (await Container().ReadContainerAsync(cancellationToken: TestContext.Current.CancellationToken)).Resource.IndexingPolicy.CompositeIndexes;
            metadata.CompositeIndexes.Select(i => Spell(i.Paths.Select(p => (p.Path, p.Descending))))
                .Should().Equal(read.Select(i => Spell(i.Select(p => (p.Path, p.Order == CompositePathSortOrder.Descending)))),
                    "the reader carries each composite index the container's own read reports");
        }

        // ── Schema factory ────────────────────────────────────────────────────────

        static java.util.Map Operand(bool listContainers)
        {
            // The account under test, not the emulator: these tests read back the container the
            // fixture built, and the fixture builds it wherever COSMOS_TEST_ENDPOINT points.
            var operand = new java.util.HashMap();
            operand.put("endpoint", Endpoint);
            operand.put("key", Key);
            operand.put("serviceTarget", CosmosEmulator.ServiceTargetOperand);
            operand.put("database", DatabaseName);
            operand.put("connectionMode", "gateway");

            if (listContainers)
            {
                var containers = new java.util.ArrayList();
                containers.add("products");
                operand.put("containers", containers);
            }

            return operand;
        }

        static CosmosTable? Products(bool listContainers)
        {
            var schema = new CosmosSchemaFactory().create(null!, "cosmos", Operand(listContainers));
            return schema.tables().get("products") as CosmosTable;
        }

        [Fact]
        public void SchemaFactoryBuildsASchemaFromNamedContainers()
        {
            Container();
            Products(listContainers: true).Should().NotBeNull();
        }

        [Fact]
        public void SchemaFactoryDiscoversContainersWhenNoneAreNamed()
        {
            Container();
            Products(listContainers: false).Should().NotBeNull();
        }

        [Fact]
        public void SchemaFactoryTableCarriesTheContainerMetadata()
        {
            Container();

            var table = Products(listContainers: true)!;

            table.Container.Name.Should().Be("products");
            table.Container.PartitionKeyPaths.Should().Equal("/category");
        }

        /// <remarks>
        /// The fixture declares <c>/name</c> in both the full text policy and the full text index, and
        /// the read has to bring that back. Checked against a service rather than a hand-built
        /// <c>ContainerProperties</c>, and inconclusive only where the container's own read by the SDK
        /// reports neither, as the emulator's does: it discards both on create.
        /// </remarks>
        [Fact]
        public async Task SchemaFactoryTableCarriesTheFullTextDeclaration()
        {
            var declared = await ReadReportsFullText();
            var table = Products(listContainers: true)!;

            if (declared == false)
            {
                table.Container.FullTextPaths.Should().BeEmpty("the container's own read reports no full text policy or index");
                Assert.Skip("This service's read of the fixture's container reports no full text policy or index.");
            }

            table.Container.FullTextPaths.Should().Contain("/name");
            table.Container.IsPathFullTextSearchable("/name").Should().BeTrue();
            table.Container.IsPathFullTextSearchable("/price").Should().BeFalse();
        }

        /// <summary>
        /// Whether the fixture's container, read by the SDK alone, reports a full text policy or index.
        /// </summary>
        static async Task<bool> ReadReportsFullText()
        {
            var read = (await Container().ReadContainerAsync(cancellationToken: TestContext.Current.CancellationToken)).Resource;
            return read.FullTextPolicy?.FullTextPaths?.Count > 0 || read.IndexingPolicy?.FullTextIndexes?.Count > 0;
        }

        // ── What the adapter reports about what it did ────────────────────────────

        /// <summary>
        /// Collects every measurement the adapter's meter emits while <paramref name="body"/> runs.
        /// </summary>
        /// <remarks>
        /// Subscribed by meter name and asserted by instrument name, so that a rename fails here rather
        /// than silently stopping every collector configured against the old name.
        /// </remarks>
        static async Task<List<(string Instrument, double Value, Dictionary<string, object?> Tags)>> Collect(Func<Task> body)
        {
            var measurements = new List<(string, double, Dictionary<string, object?>)>();

            using var listener = new MeterListener();

            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == CosmosInstrumentation.Name)
                    l.EnableMeasurementEvents(instrument);
            };

            void Record<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
                where T : struct
            {
                var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var tag in tags)
                    copy[tag.Key] = tag.Value;

                lock (measurements)
                    measurements.Add((instrument.Name, Convert.ToDouble(value), copy));
            }

            listener.SetMeasurementEventCallback<double>(Record);
            listener.SetMeasurementEventCallback<long>(Record);
            listener.Start();

            await body();

            lock (measurements)
                return [.. measurements];
        }

        [Fact]
        public async Task AQueryReportsWhatItWasCharged()
        {
            var measurements = await Collect(() => Execute(Query(Builder())));

            var charges = measurements.Where(m => m.Instrument == "cosmos.request_charge").ToList();

            charges.Should().NotBeEmpty("every response carries a charge and every charge is recorded");
            charges.Should().OnlyContain(m => m.Value > 0);
            charges.Should().OnlyContain(m => (string?)m.Tags["cosmos.request_kind"] == CosmosInstrumentation.Kinds.Query);
            charges.Should().OnlyContain(m => (string?)m.Tags["cosmos.container"] == "products");

            // One response counted per charge measured. The two travel together by construction, and
            // the count is what tells a query answered in one page from one answered in forty.
            measurements.Where(m => m.Instrument == "cosmos.responses").Should().HaveSameCount(charges);
        }

        /// <remarks>
        /// The kind tag is what makes the point read visible at all: it is charged and counted like any
        /// other request, and without the tag it is indistinguishable from the query it replaced.
        /// </remarks>
        [Fact]
        public async Task APointReadReportsUnderItsOwnKind()
        {
            var builder = Builder();
            builder.Where = "c.id = \"1\" AND c.category = \"bikes\"";

            var query = new CosmosQuery(builder.Build(), new CosmosParameterList().Parameters, ["bikes"], null, "1", PartitionKeyIsComplete: true);

            var measurements = await Collect(() => Execute(query));

            var charges = measurements.Where(m => m.Instrument == "cosmos.request_charge").ToList();

            charges.Should().ContainSingle("a point read is one request");
            charges[0].Tags["cosmos.request_kind"].Should().Be(CosmosInstrumentation.Kinds.PointRead);
        }

        /// <summary>
        /// Runs a statement with a listener attached to the adapter's activity source, returning the
        /// span it produced.
        /// </summary>
        /// <remarks>
        /// The body runs under an activity of its own, whose trace the adapter's span joins, so that only a
        /// span of the body's statement is taken, whatever else stops meanwhile on another flow. The assembly
        /// runs one test at a time (TestInitialization), so nothing does today; this keeps the reading right
        /// if that changes.
        /// </remarks>
        static async Task<Activity?> Trace(Func<Task> body)
        {
            Activity? captured = null;

            using var root = new Activity(nameof(Trace)).Start();

            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == CosmosInstrumentation.Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (activity.TraceId == root.TraceId)
                        captured = activity;
                },
            };

            ActivitySource.AddActivityListener(listener);

            await body();

            return captured;
        }

        [Fact]
        public async Task AQuerySpanCarriesTheStatementAndItsTotalCost()
        {
            var activity = await Trace(() => Execute(Query(Builder())));

            activity.Should().NotBeNull();
            activity!.OperationName.Should().Be("cosmos.query");
            activity.GetTagItem("cosmos.container").Should().Be("products");
            activity.GetTagItem("db.query.text").Should().Be(Builder().Build());

            // The total across continuations, which is what the whole statement cost rather than what
            // any one page of it did.
            activity.GetTagItem("cosmos.request_charge").Should().BeOfType<double>().Which.Should().BeGreaterThan(0);
            activity.GetTagItem("cosmos.pages").Should().BeOfType<int>().Which.Should().BeGreaterThan(0);
        }

        /// <summary>
        /// Index metrics arrive only where the caller asked for them.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Off is the default because the service computes the answer per query. The absence is
        /// asserted as firmly as the presence: a flag that is on regardless is a cost paid by every
        /// caller who never reads it.
        /// </para>
        /// <para>
        /// Asked, the span carries what the service sends the statement asked by the SDK alone, a report or
        /// none: a report the adapter rewrote or made up fails on every release, and one it did not ask for
        /// or did not carry wherever the service sends one. Inconclusive after that where the service sends
        /// none, as the emulator's releases before EN20261123 do. From EN20261123 it returns a report for
        /// every statement, naming no index in any.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task IndexMetricsArriveOnlyWhereTheyWereAskedFor()
        {
            static async Task Run(bool indexMetrics)
            {
                var executor = new CosmosQueryExecutor(Container(), indexMetrics);
                await ListCursor.CollectAsync(await executor.OpenAsync(Query(Builder())));
            }

            (await Trace(() => Run(indexMetrics: false)))!.GetTagItem("cosmos.index_metrics").Should().BeNull();

            var sent = await ServiceIndexMetrics(Query(Builder()));

            (await Trace(() => Run(indexMetrics: true)))!.GetTagItem("cosmos.index_metrics")
                .Should().Be(sent, "the span carries what the service sends the statement asked by the SDK alone, a report or none");

            if (sent is null)
                Assert.Skip("This account returns no index metrics to a statement that asks for them, and the span carried none.");
        }

        // ── What the lookup join's restriction costs ──────────────────────────────

        /// <summary>
        /// The form a lookup join emits is served by the index rather than by a scan.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the measurement the whole feature turns on. A lookup join replaces "read the
        /// container" with "read the container where the key is one of these hundred" — and if that
        /// predicate is not index-served, it has replaced a scan with a scan plus a hundred-term
        /// filter, which is worse than what it set out to improve.
        /// </para>
        /// <para>
        /// A hundred terms because that is the batch size the node renders, so this is the statement
        /// the service will actually be given rather than a small illustration of one.
        /// </para>
        /// <para>
        /// Inconclusive on the emulator, whose releases before EN20261123 return no index metrics and
        /// whose reports since name no index, whatever the statement filters. That is asked of the
        /// service rather than taken from which endpoint answered: a report naming no index is
        /// inconclusive only where a plain equality's names none either, so on a service that names
        /// them it fails. Both are asked by the SDK alone, so that what is skipped on is what the service
        /// answered; that the adapter asks for the report and carries it is
        /// <see cref="IndexMetricsArriveOnlyWhereTheyWereAskedFor"/>'s.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task TheLookupRestrictionIsServedByTheIndex()
        {
            var names = new List<string>();
            var parameters = new CosmosParameterList("@k");

            // One real key and ninety-nine repeats, which is what a short batch pads to.
            for (var i = 0; i < 100; i++)
                names.Add(parameters.Add("bikes"));

            var sql = $"SELECT VALUE c FROM products c WHERE c.category IN ({string.Join(", ", names)})";
            var query = new CosmosQuery(sql, parameters.Parameters);

            if (await ServiceIndexMetrics(query) is not string metrics)
            {
                Assert.Skip("This account returns no index metrics.");
                return;
            }

            // JSON, and measured to be so rather than assumed -- the documented prose form is what the
            // portal renders, not what the header carries:
            //   {"UtilizedIndexes":{"SingleIndexes":[{"IndexSpec":"/category/?"}]},"PotentialIndexes":...}
            //
            // Read rather than searched, because the two sections mean opposite things: a path named
            // under Potential is a path the query did *not* use, and a substring match over the whole
            // report would count that as a pass.
            using var report = JsonDocument.Parse(metrics);

            // Naming none is what this would find of a restriction no index serves, unless the service names
            // none whatever it is asked, which the plainest equality over an indexed path says.
            if (NamesAnIndex(report) == false)
            {
                var equality = new CosmosParameterList("@k");
                var control = await ServiceIndexMetrics(new CosmosQuery($"SELECT VALUE c FROM products c WHERE c.name = {equality.Add("Sprint")}", equality.Parameters));
                control.Should().NotBeNull("a service that returns index metrics returns them for every statement that asks");

                using var plain = JsonDocument.Parse(control!);
                if (NamesAnIndex(plain) == false)
                    Assert.Skip("This service names no index in its index metrics, of an equality over an indexed path no more than of this: " + metrics);
            }

            var utilized = Section(report, "Utilized")
                .GetProperty("SingleIndexes")
                .EnumerateArray()
                .Select(x => x.GetProperty("IndexSpec").GetString())
                .ToList();

            utilized.Should().Contain(x => x!.Contains("/category"),
                "an IN over a hundred keys should use the index on the path it restricts: " + metrics);
        }

        /// <summary>
        /// The index metrics the service answers a statement the SDK alone asks it with, or <c>null</c> where it answers
        /// none: what the service said, apart from what the adapter makes of it.
        /// </summary>
        static async Task<string?> ServiceIndexMetrics(CosmosQuery query)
        {
            using var iterator = Container().GetItemQueryStreamIterator(CosmosQueryExecutor.CreateDefinition(query),
                requestOptions: new QueryRequestOptions { PopulateIndexMetrics = true });
            using var response = await iterator.ReadNextAsync(TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();

            return response.IndexMetrics is { Length: > 0 } metrics ? metrics : null;
        }

        /// <summary>
        /// A section of an index metrics report, named as Azure was measured to name it, <c>UtilizedIndexes</c> or
        /// <c>PotentialIndexes</c>, or as the emulator does from EN20261123, <c>Utilized</c> or <c>Potential</c>. A report
        /// that has it under neither fails.
        /// </summary>
        static JsonElement Section(JsonDocument report, string name) =>
            report.RootElement.TryGetProperty(name + "Indexes", out var section) ? section : report.RootElement.GetProperty(name);

        /// <summary>Whether a report names an index of any kind, utilized or potential.</summary>
        static bool NamesAnIndex(JsonDocument report) =>
            new[] { "Utilized", "Potential" }.Any(name => Section(report, name).EnumerateObject().Any(indexes => indexes.Value.GetArrayLength() > 0));

        // ── Request options ───────────────────────────────────────────────────────

        /// <remarks>
        /// One logical partition lives on one physical partition, so a query pinned to one has nothing
        /// for a second worker to read. The SDK otherwise sizes its fan-out for a query that might span
        /// every partition.
        /// </remarks>
        [Fact]
        public void APinnedPartitionKeyNeedsNoConcurrency()
        {
            var query = new CosmosQuery("SELECT VALUE c FROM products c", Array.Empty<CosmosParameter>());

            var pinned = CosmosQueryExecutor.CreateRequestOptions(query, new PartitionKey("bikes"));
            pinned.PartitionKey.Should().Be(new PartitionKey("bikes"));
            pinned.MaxConcurrency.Should().Be(1);
        }

        /// <remarks>
        /// Measured on the probe account: with optimistic direct execution and a partition key,
        /// <c>ORDER BY RANK</c> came back unranked. A pinned statement is the one it would apply to.
        /// </remarks>
        [Fact]
        public void APinnedStatementIsNotExecutedOptimistically()
        {
            var query = new CosmosQuery("SELECT TOP 2 VALUE c FROM products c ORDER BY RANK FULLTEXTSCORE(c.d, @p0)", Array.Empty<CosmosParameter>());

            CosmosQueryExecutor.CreateRequestOptions(query, new PartitionKey("bikes")).EnableOptimisticDirectExecution.Should().BeFalse();
        }

        /// <remarks>
        /// A cross-partition query is left alone. How much concurrency it wants depends on the
        /// container's spread, which this does not know — and the SDK's own default is a better guess
        /// than a constant invented here.
        /// </remarks>
        [Fact]
        public void ACrossPartitionQueryKeepsTheSdkDefault()
        {
            var query = new CosmosQuery("SELECT VALUE c FROM products c", Array.Empty<CosmosParameter>());

            var options = CosmosQueryExecutor.CreateRequestOptions(query, null);
            options.PartitionKey.Should().BeNull();
            options.MaxConcurrency.Should().BeNull();
        }

        [Fact]
        public void APushedLimitBecomesThePageSize()
        {
            var query = new CosmosQuery("SELECT VALUE c FROM products c OFFSET 0 LIMIT 5", Array.Empty<CosmosParameter>(), MaxItemCount: 5);

            CosmosQueryExecutor.CreateRequestOptions(query, null).MaxItemCount.Should().Be(5);
        }

        // ── Three-valued logic, which decides what a disjunction may be weakened to ──

        /// <summary>Runs a predicate and returns the ids it matched.</summary>
        static async Task<List<string>> Matching(string where)
        {
            var builder = Builder();
            builder.Where = where;
            builder.SelectValue("c.id");

            var ids = new List<string>();
            foreach (var element in await Execute(Query(builder)))
                ids.Add(element.GetString()!);

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>
        /// What the service does with an undefined property, which decides which expressions imply a
        /// path is defined.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The prerequisite for weakening a disjunction. `a OR b` with `b` untranslatable can push
        /// `a OR w` for any `w` that `b` implies, and `IS_DEFINED` of the paths `b` mentions is the
        /// candidate — but only for expressions that cannot be true when the path is absent.
        /// </para>
        /// <para>
        /// Document 4 has no <c>price</c>. Everything below turns on whether it comes back.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task AnUndefinedPropertyIsNotReachedByAComparisonEvenUnderNot()
        {
            // The baseline: IS_DEFINED answers about absence, so its negation finds the absent one.
            (await Matching("NOT IS_DEFINED(c.price)")).Should().Contain("4");

            // A comparison on an absent property is undefined rather than false — so negating it does
            // not make it true, and document 4 is not matched either way.
            (await Matching("c.price > 5")).Should().NotContain("4");
            (await Matching("NOT (c.price > 5)")).Should().NotContain("4",
                "if NOT of an undefined comparison were true, negation would break the implication");

            // Which is the finding: it is not polarity that decides, but whether the expression can
            // observe absence. A comparison cannot, at either polarity; IS_DEFINED can.
        }

        /// <summary>
        /// Whether <c>= null</c> is a comparison or a test for absence.
        /// </summary>
        /// <remarks>
        /// The second thing a weakening needs to know. If <c>c.price = null</c> matched the document
        /// without a <c>price</c>, it would be observing absence and could not imply the path is
        /// defined.
        /// </remarks>
        [Fact]
        public async Task NullIsNotUndefined()
        {
            (await Matching("c.price = null")).Should().NotContain("4",
                "an absent property is undefined, which is not null");

            (await Matching("NOT (c.price = null)")).Should().NotContain("4",
                "and negating it does not reach the absent one either");
        }

        // ── The composite index requirement ───────────────────────────────────────

        /// <summary>
        /// A multi-key <c>ORDER BY</c> needs a composite index spanning its keys, and a single-key one
        /// does not.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the premise <see cref="CosmosContainerMetadata.IsSortSupported"/> is built on, and
        /// until now it was documentation rather than measurement: the guard refuses to push a
        /// multi-key sort without a matching composite index, and if the service were the more
        /// permissive of the two, that refusal would cost pushdown on every multi-key sort for nothing.
        /// </para>
        /// <para>
        /// Measured against its own container, built with the default indexing policy and so with no
        /// composite indexes at all — the fixture's container has one, which is exactly what would hide
        /// the effect. The single-key sort is asserted alongside so that a container which rejected
        /// sorting outright could not pass for a container that rejects only the multi-key form.
        /// </para>
        /// <para>
        /// Inconclusive where the environment accepts the multi-key form — the emulator does — but
        /// <em>detected</em> rather than assumed from the endpoint: an emulator that starts refusing it
        /// makes this assert instead of skip, which is the point of not writing the gap in as a constant.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task AMultiKeyOrderByNeedsACompositeIndex()
        {
            // Two different reasons to report inconclusive, and this is the first: no service at
            // all. Detecting the gap replaced an endpoint check, and must not also drop the
            // reachability check that endpoint check was doing incidentally — a run with nothing to
            // ask is not the same as a service that answers permissively, and CI has legs of both
            // kinds.
            Container();

            var database = _client!.GetDatabase(DatabaseName);
            var name = "no_composite_index";

            // Default indexing policy: every path indexed, no composite index over any pair of them.
            var properties = new ContainerProperties(name, "/category");

            try { await database.GetContainer(name).DeleteContainerAsync(); } catch (CosmosException) { }
            var container = (await database.CreateContainerIfNotExistsAsync(properties)).Container;

            try
            {
                var read = await container.ReadContainerAsync();
                read.Resource.IndexingPolicy.CompositeIndexes.Should().BeEmpty("the premise of this measurement is a container with none");

                foreach (var json in new[]
                {
                    """{"id":"1","category":"bikes","price":120}""",
                    """{"id":"2","category":"bikes","price":340}""",
                })
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    await container.CreateItemStreamAsync(stream, new PartitionKey("bikes"));
                }

                static async Task<CosmosException?> Run(Container container, string sql)
                {
                    try
                    {
                        using var iterator = container.GetItemQueryStreamIterator(new QueryDefinition(sql));
                        while (iterator.HasMoreResults)
                        {
                            using var response = await iterator.ReadNextAsync();
                            response.EnsureSuccessStatusCode();
                        }

                        return null;
                    }
                    catch (CosmosException e)
                    {
                        return e;
                    }
                }

                var single = await Run(container, $"SELECT VALUE c FROM {name} c ORDER BY c.price");
                var multi = await Run(container, $"SELECT VALUE c FROM {name} c ORDER BY c.category, c.price");

                single.Should().BeNull("a single-key sort is served by the range index every path gets");

                // The gap itself, detected: an environment that accepts the multi-key form without a
                // composite index is not implementing them, and has nothing to say about the guard.
                if (multi is null)
                {
                    Assert.Skip(
                        "This service accepts a multi-key ORDER BY over a container with no composite index, so it does not implement them and cannot answer what the sort guard is built on.");
                }

                multi!.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest,
                    "the guard exists because the service refuses this without a composite index");
            }
            finally
            {
                try { await container.DeleteContainerAsync(); } catch (CosmosException) { }
            }
        }

        // ── Where the service puts nulls ──────────────────────────────────────────

        /// <summary>
        /// Nulls and absent properties sort below everything ascending, and above everything
        /// descending; a predicate excluding both leaves an ordering with neither.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the premise the whole null-placement rule rests on, and until now it was prose in
        /// <c>DESIGN.md</c> rather than a measurement anything reran. <c>CosmosSort</c> refuses a
        /// nullable key whose placement conflicts, and accepts one the query has emptied of nulls —
        /// both decisions are wrong, silently and in the rows, if the service does not order this
        /// way.
        /// </para>
        /// <para>
        /// It is easy to read the service's behaviour as agreeing with SQL when it does not. SQL has
        /// no single answer here: SQL Server, MySQL and SQLite sort nulls first ascending, while
        /// PostgreSQL and Oracle sort them last. Calcite's default is the second of those —
        /// <c>NullCollation.HIGH</c>, so ascending means nulls last — which is why Cosmos putting
        /// them first is a conflict rather than a match.
        /// </para>
        /// <para>
        /// Its own container, seeded with a value of each JSON type alongside an explicit null and an
        /// absent property, because the fixture's documents carry no explicit null and the two are
        /// exactly what must be told apart. Asserted rather than skipped where it disagrees: there is
        /// no service that could answer differently and leave the rule standing.
        /// </para>
        /// </remarks>
        [Fact]
        public async Task NullAndAbsentSortFirstAscendingAndLastDescending()
        {
            Container();

            var database = _client!.GetDatabase(DatabaseName);
            var name = "null_placement";
            var properties = new ContainerProperties(name, "/category");

            try { await database.GetContainer(name).DeleteContainerAsync(); } catch (CosmosException) { }
            var container = (await database.CreateContainerIfNotExistsAsync(properties)).Container;

            try
            {
                foreach (var json in new[]
                {
                    """{"id":"string","category":"c","v":"apple"}""",
                    """{"id":"number","category":"c","v":5}""",
                    """{"id":"boolean","category":"c","v":true}""",
                    """{"id":"null","category":"c","v":null}""",
                    """{"id":"absent","category":"c"}""",
                })
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
                    using var response = await container.CreateItemStreamAsync(stream, new PartitionKey("c"));
                    response.EnsureSuccessStatusCode();
                }

                static async Task<List<string>> Ids(Container container, string sql)
                {
                    var ids = new List<string>();

                    using var iterator = container.GetItemQueryStreamIterator(new QueryDefinition(sql));
                    while (iterator.HasMoreResults)
                    {
                        using var response = await iterator.ReadNextAsync();
                        response.EnsureSuccessStatusCode();

                        using var document = await JsonDocument.ParseAsync(response.Content);
                        foreach (var row in document.RootElement.GetProperty("Documents").EnumerateArray())
                            ids.Add(row.GetProperty("id").GetString()!);
                    }

                    return ids;
                }

                // Ascending is the total order over JSON types: undefined < null < boolean < number
                // < string. Descending is its exact reverse, null placement included, there being no
                // separate control over where they go.
                (await Ids(container, $"SELECT c.id FROM {name} c ORDER BY c.v"))
                    .Should().Equal("absent", "null", "boolean", "number", "string");

                (await Ids(container, $"SELECT c.id FROM {name} c ORDER BY c.v DESC"))
                    .Should().Equal("string", "number", "boolean", "null", "absent");

                // The absent document is returned rather than dropped, which is what makes the
                // placement a question about order rather than about membership.
                (await Ids(container, $"SELECT c.id FROM {name} c ORDER BY c.v")).Should().Contain("absent");

                // And the guard the sort rule accepts a nullable key on: SQL IS NOT NULL renders as
                // this pair, and it has to remove both senses of absent, not one of them.
                (await Ids(container, $"SELECT c.id FROM {name} c WHERE IS_DEFINED(c.v) AND NOT IS_NULL(c.v) ORDER BY c.v"))
                    .Should().Equal("boolean", "number", "string");

                (await Ids(container, $"SELECT c.id FROM {name} c WHERE IS_DEFINED(c.v) AND NOT IS_NULL(c.v) ORDER BY c.v DESC"))
                    .Should().Equal("string", "number", "boolean");
            }
            finally
            {
                try { await container.DeleteContainerAsync(); } catch (CosmosException) { }
            }
        }

    }

}
