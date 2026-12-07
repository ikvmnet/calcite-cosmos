using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Adapter.Tests.Sql;
using Apache.Calcite.Cosmos.Facts;

using FluentAssertions;
using FluentAssertions.Execution;

using Microsoft.Azure.Cosmos;

using Newtonsoft.Json.Linq;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Measurements
{

    /// <summary>
    /// What the service does with an order, measured: the facts <see cref="CosmosServiceOrder"/> and the sort's acceptance
    /// rest on, one test each, each a row of <c>CosmosAxioms</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Against whatever account the suite resolves</b> — see <see cref="CosmosEmulator"/>. Where the emulator and Azure
    /// agree a test asserts on both. Where they part — Azure refuses an <c>ORDER BY</c> over an excluded path, compares two
    /// constants by UTF-16, refuses a direction on <c>ORDER BY RANK</c> — the test <em>detects</em> the emulator's
    /// answer and skips rather than assuming it from the endpoint, so that an emulator that starts behaving as Azure does
    /// makes it assert. Measured on the probe account on 2026-10-16.
    /// </para>
    /// <para>
    /// <b>One partition.</b> The merge of two partitions needs a container past 10,000 RU/s, which no test provisions:
    /// <see cref="CosmosOrderMergeMeasurementTests"/> reads one a caller names. Every container here shares the
    /// database's 400 RU/s, and the database is deleted when the class ends.
    /// </para>
    /// </remarks>
    public class CosmosServiceOrderMeasurementTests : IClassFixture<CosmosServiceOrderMeasurementTests.Fixture>
    {

        /// <summary>
        /// The class's one-time setup and teardown.
        /// </summary>
        public sealed class Fixture : IAsyncLifetime
        {

            public async ValueTask InitializeAsync() => await Initialize();

            public ValueTask DisposeAsync() { Cleanup(); return default; }

        }

        static string DatabaseName => CosmosEmulator.DatabaseName("order");

        /// <summary>The strings, either side of U+D800, and the two orders' disagreement among them.</summary>
        static readonly (string Id, string S)[] Strings =
        [
            ("low", "퟿"), ("a", "a"), ("B", "B"), ("e000", ""), ("ff21", "Ａ"), ("smile", "\U0001F600"), ("empty", ""),
        ];

        /// <summary>One value of each JSON type, and nothing, in the service's type order.</summary>
        static readonly string[] Types =
        [
            """{"id":"absent","pk":"a"}""",
            """{"id":"null","pk":"a","v":null}""",
            """{"id":"false","pk":"a","v":false}""",
            """{"id":"true","pk":"a","v":true}""",
            """{"id":"minus","pk":"a","v":-1}""",
            """{"id":"half","pk":"a","v":1.5}""",
            """{"id":"blank","pk":"a","v":""}""",
            """{"id":"word","pk":"a","v":"a"}""",
            """{"id":"array","pk":"a","v":[1]}""",
            """{"id":"object","pk":"a","v":{"a":1}}""",
        ];

        static CosmosClient? _client;
        static Database? _database;
        static Database? _made;
        static string? _unavailable;

        static async Task Initialize()
        {
            var options = new CosmosClientOptions
            {
                ConnectionMode = ConnectionMode.Gateway,
                RequestTimeout = TimeSpan.FromSeconds(CosmosEmulator.IsEmulator ? 5 : 30),
            };

            if (CosmosEmulator.IsEmulator)
            {
                options.LimitToEndpoint = true;
                options.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            try
            {
                if (CosmosEmulator.Endpoint is not string endpoint || CosmosEmulator.Key is not string key)
                {
                    _unavailable = "No account is reachable.";
                    return;
                }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(CosmosEmulator.IsEmulator ? 10 : 120));
                _client = new CosmosClient(endpoint, key, options);

                try
                {
                    _database = (await _client.CreateDatabaseIfNotExistsAsync(DatabaseName, 400, cancellationToken: cts.Token)).Database;
                }
                catch (CosmosException e) when (e.StatusCode == HttpStatusCode.BadRequest)
                {
                    // A serverless account takes no throughput.
                    _database = (await _client.CreateDatabaseIfNotExistsAsync(DatabaseName, cancellationToken: cts.Token)).Database;
                }

                _made = _database;

                var strings = await Fresh(new ContainerProperties("strings", "/pk"), cts.Token);
                foreach (var (id, s) in Strings)
                    await Write(strings, new JObject { ["id"] = id, ["pk"] = "a", ["s"] = s, ["a"] = 1, ["text"] = id == "a" ? "cosmos cosmos cosmos" : id == "B" ? "cosmos" : "other" }.ToString(Newtonsoft.Json.Formatting.None), cts.Token);

                var types = await Fresh(new ContainerProperties("types", "/pk"), cts.Token);
                foreach (var json in Types)
                    await Write(types, json, cts.Token);

                await Fresh(new ContainerProperties("numbers", "/pk"), cts.Token);

                var excluding = new ContainerProperties("excluded", "/pk");
                excluding.IndexingPolicy.IncludedPaths.Add(new IncludedPath { Path = "/*" });
                excluding.IndexingPolicy.ExcludedPaths.Add(new ExcludedPath { Path = "/x/?" });
                var excluded = await Fresh(excluding, cts.Token);
                foreach (var (id, x) in new[] { ("X1", 1), ("X2", 3), ("X3", 2) })
                    await Write(excluded, $$"""{"id":"{{id}}","pk":"a","x":{{x}},"y":{{x}}}""", cts.Token);

                var computing = new ContainerProperties("computed", "/pk");
                computing.ComputedProperties.Add(new ComputedProperty { Name = "cp_lower", Query = "SELECT VALUE LOWER(c.s) FROM c" });
                computing.ComputedProperties.Add(new ComputedProperty { Name = "cp_neg", Query = "SELECT VALUE 0 - c.n FROM c" });
                computing.IndexingPolicy.IncludedPaths.Add(new IncludedPath { Path = "/*" });
                computing.IndexingPolicy.IncludedPaths.Add(new IncludedPath { Path = "/cp_lower/?" });
                var computed = await Fresh(computing, cts.Token);
                foreach (var (id, s, n) in new[] { ("P1", "Alpha", 1), ("P2", "beta", 2), ("P3", "Gamma", 3) })
                    await Write(computed, $$"""{"id":"{{id}}","pk":"a","s":"{{s}}","n":{{n}}}""", cts.Token);
            }
            catch (Exception e)
            {
                _unavailable = e.Message;
                _database = null;
            }
        }

        static async Task<Container> Fresh(ContainerProperties properties, CancellationToken cancellation)
        {
            try { await _database!.GetContainer(properties.Id).DeleteContainerAsync(cancellationToken: cancellation); } catch (CosmosException) { }
            return (await _database!.CreateContainerIfNotExistsAsync(properties, cancellationToken: cancellation)).Container;
        }

        static async Task Write(Container container, string json, CancellationToken cancellation)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            using var response = await container.CreateItemStreamAsync(stream, new PartitionKey("a"), cancellationToken: cancellation);
            response.EnsureSuccessStatusCode();
        }

        static void Cleanup()
        {
            // The database the class made, half made among them: none where it reached no service.
            try { _made?.DeleteAsync().GetAwaiter().GetResult(); } catch (CosmosException) { }
            _client?.Dispose();
            _client = null;
            _database = null;
            _made = null;
        }

        static Container Container(string name)
        {
            if (_database is null)
                Assert.Skip("These need a service. " + _unavailable);

            return _database!.GetContainer(name);
        }

        /// <summary>
        /// Runs a statement and answers its rows as JSON text, or the service's refusal.
        /// </summary>
        static async Task<(List<string>? Rows, CosmosException? Refused)> Run(Container container, QueryDefinition query)
        {
            var rows = new List<string>();

            try
            {
                using var iterator = container.GetItemQueryIterator<JToken>(query);
                while (iterator.HasMoreResults)
                    foreach (var row in await iterator.ReadNextAsync())
                        rows.Add(row.Type == JTokenType.String ? (string)row! : row.ToString(Newtonsoft.Json.Formatting.None));

                return (rows, null);
            }
            catch (CosmosException e)
            {
                return (null, e);
            }
        }

        static async Task<List<string>> Rows(Container container, string sql, params (string Name, object Value)[] parameters)
        {
            var query = new QueryDefinition(sql);
            foreach (var (name, value) in parameters)
                query = query.WithParameter(name, value);

            var (rows, refused) = await Run(container, query);
            refused.Should().BeNull(sql);
            return rows!;
        }

        static async Task Refuses(Container container, string sql)
        {
            var (_, refused) = await Run(container, new QueryDefinition(sql));

            refused.Should().NotBeNull(sql + " is refused");
            refused!.StatusCode.Should().Be(HttpStatusCode.BadRequest, sql);
        }

        // ── Strings ───────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// A document's strings are ordered, compared and extremed by code point, with no collation: U+E000 below
        /// U+1F600, where Calcite's UTF-16 order puts it above; a string holding U+0000 too on Azure, U+0000 the least, and
        /// on the emulator as it stores it.
        /// </summary>
        [Fact, CosmosPins("Service.StringOrderIsCodePoint")]
        public async Task ADocumentsStringsOrderByCodePoint()
        {
            var strings = Container("strings");
            await CosmosOutcomeHarness.Holds(strings, "Service.StringOrderIsCodePoint");
            (await Rows(strings, "SELECT VALUE MAX(c.s) FROM c")).Should().Equal("\U0001F600");
        }

        /// <summary>
        /// The emulator orders, compares and extremes a string as it stores it, U+FDD0 escaped as well as U+0000
        /// (<see cref="EmulatorStoredText"/>): U+FDD0 as U+FDD0 <c>1</c>, which sorts where code point order puts U+FDD0,
        /// and U+0000 as U+FDD0 <c>0</c>, above U+E000, where Calcite puts it least.
        /// A value sent in that spelling is compared with it as stored. Azure orders U+0000 least, and there the test skips.
        /// Measured on both images on 2026-10-31.
        /// </summary>
        [Fact]
        public async Task TheEmulatorEscapesUFDD0Too()
        {
            if (_database is null)
                Assert.Skip("These need a service. " + _unavailable);

            string[] strings = ["", "0", "1", "a", "z", "\u0001", "\0", "\0a", "a\0", "﷏", "﷐", "﷐0", "﷐1", "﷐a", "\0﷐", "﷑", "", "￿"];
            var escapes = await Fresh(new ContainerProperties("escapes", "/pk"), TestContext.Current.CancellationToken);
            for (var i = 0; i < strings.Length; i++)
                await Write(escapes, new JObject { ["id"] = $"e{i:D2}", ["pk"] = "a", ["s"] = strings[i] }.ToString(Newtonsoft.Json.Formatting.None), TestContext.Current.CancellationToken);

            var ascending = await Rows(escapes, "SELECT VALUE c.s FROM c ORDER BY c.s ASC");
            if (ascending[0] == "\0" || ascending[1] == "\0")
                Assert.Skip("This service orders U+0000 least, as Azure does; the emulator orders it as it stores it.");

            var stored = strings.OrderBy(EmulatorStoredText.Of, StringComparer.Ordinal).ToList();
            ascending.Should().Equal(stored, "the order is the stored spelling's, by code point");
            (await Rows(escapes, "SELECT VALUE c.s FROM c ORDER BY c.s DESC")).Should().Equal(Enumerable.Reverse(stored), "and DESC its exact reverse");
            (await Rows(escapes, "SELECT VALUE MIN(c.s) FROM c")).Should().Equal(stored[0]);
            (await Rows(escapes, "SELECT VALUE MAX(c.s) FROM c")).Should().Equal(stored[^1]);

            foreach (var v in new[] { "\0", "﷐", "﷐0", "a", "" })
            {
                var sent = EmulatorStoredText.Of(v);
                (await Rows(escapes, "SELECT VALUE c.s FROM c WHERE c.s > @p", ("@p", sent))).Order(StringComparer.Ordinal)
                    .Should().Equal(strings.Where(s => string.CompareOrdinal(EmulatorStoredText.Of(s), sent) > 0).Order(StringComparer.Ordinal), $"> {v} sent as stored");
                (await Rows(escapes, "SELECT VALUE c.s FROM c WHERE c.s < @p", ("@p", sent))).Order(StringComparer.Ordinal)
                    .Should().Equal(strings.Where(s => string.CompareOrdinal(EmulatorStoredText.Of(s), sent) < 0).Order(StringComparer.Ordinal), $"< {v} sent as stored");
            }

            // Without U+0000 the stored order is code point order: U+FDD0 is no order defect.
            stored.Where(s => s.Contains('\0') == false).Should().Equal(strings.Where(s => s.Contains('\0') == false).Order(StringComparer.Ordinal));
        }

        /// <summary>
        /// A lone surrogate written as a JSON escape is stored as U+FFFD on Azure, a unit of the high band: what the
        /// theory's rule of what is stored reads as data, so that a <c>pattern</c> admitting a surrogate proves nothing of
        /// the high band of what is stored.
        /// </summary>
        /// <remarks>
        /// An emulator refuses the write as a request it cannot parse, so there the measurement skips. The vnext-preview
        /// image answers 403 and the one CI runs answers 400, both with "Failed to parse Json request", so the refusal is
        /// read from either code rather than one. Measured on the probe account on 2026-10-16.
        /// </remarks>
        [Fact, CosmosPins("Service.LoneSurrogateIsStoredAsReplacement")]
        public async Task ALoneSurrogateIsStoredAsTheReplacementCharacter()
        {
            if (_database is null)
                Assert.Skip("These need a service. " + _unavailable);

            var stored = await Fresh(new ContainerProperties("stored", "/pk"), TestContext.Current.CancellationToken);

            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":\"lone\",\"pk\":\"a\",\"s\":\"\\ud800\"}")))
            using (var response = await stored.CreateItemStreamAsync(stream, new PartitionKey("a"), cancellationToken: TestContext.Current.CancellationToken))
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest)
                    Assert.Skip($"This service refuses a lone surrogate ({(int)response.StatusCode}), as an emulator does; Azure stores it as U+FFFD.");
                else
                    response.EnsureSuccessStatusCode();

            (await Rows(stored, "SELECT VALUE c.s FROM c WHERE c.id = 'lone'")).Should().Equal("\uFFFD");
        }

        /// <summary>
        /// Two constants are compared by UTF-16 code unit on Azure, where a document's strings are compared by code point.
        /// </summary>
        [Fact]
        public async Task TwoConstantsCompareByUtf16()
        {
            var answer = await Rows(Container("strings"), "SELECT VALUE [@a < @b, @b < @a] FROM c WHERE c.id = 'a'", ("@a", ""), ("@b", "\U0001F600"));

            if (answer.Single() == "[true,false]")
                Assert.Skip("This service compares two constants by code point, as the emulator does; Azure compares them by UTF-16.");

            answer.Should().Equal("[false,true]");
        }

        /// <summary>
        /// A range over one path whose bounds the two orders rank apart keeps nothing as a filter on Azure, though the
        /// same predicate projected is true of rows between them by code point; the emulator keeps those rows, as it does
        /// between bounds the orders rank alike.
        /// </summary>
        /// <remarks>
        /// Held in the spelling the translator writes and S reads, <c>&gt;= AND &lt;=</c>, and its <c>NOT</c>, beside
        /// <c>BETWEEN</c>, which keeps what that spelling keeps on either target. Every assertion is read before any fails,
        /// so one run records them all.
        /// </remarks>
        [Fact, CosmosPins("Service.RangeOverPartedBoundsIsEmpty")]
        public async Task ARangeWhoseBoundsTheOrdersRankApartKeepsNothing()
        {
            var strings = Container("strings");
            using var all = new AssertionScope();
            await CosmosOutcomeHarness.Holds(strings, "Service.RangeOverPartedBoundsIsEmpty");

            foreach (var (lo, hi) in new[] { ("\uE000", "\U0001F600"), ("B", "a") })
                foreach (var not in new[] { "", "NOT " })
                    (await Rows(strings, $"SELECT VALUE c.id FROM c WHERE {not}(c.s BETWEEN @lo AND @hi)", ("@lo", lo), ("@hi", hi)))
                        .Should().BeEquivalentTo(await Rows(strings, $"SELECT VALUE c.id FROM c WHERE {not}(c.s >= @lo AND c.s <= @hi)", ("@lo", lo), ("@hi", hi)), $"{not}BETWEEN {lo} AND {hi}");

            (await Rows(strings, "SELECT c.id, (c.s BETWEEN @lo AND @hi) AS r FROM c WHERE c.id = 'ff21'", ("@lo", "\uE000"), ("@hi", "\U0001F600"))).Single()
                .Should().Contain("\"r\":true", "projected, the predicate is the code point one");
        }

        // ── Types and numbers ─────────────────────────────────────────────────────────────────

        /// <summary>
        /// The type order — undefined, null, false, true, numbers, strings, arrays, objects — with <c>DESC</c> its exact
        /// reverse.
        /// </summary>
        [Fact]
        public async Task TheTypeOrderAndItsReverse()
        {
            var types = Container("types");
            var order = Types.Select(json => (string)JObject.Parse(json)["id"]!).ToList();

            (await Rows(types, "SELECT VALUE c.id FROM c ORDER BY c.v")).Should().Equal(order);
            (await Rows(types, "SELECT VALUE c.id FROM c ORDER BY c.v DESC")).Should().Equal(Enumerable.Reverse(order));
        }

        /// <summary>
        /// An int64 is held and ordered exactly, past 2^53 where a double ties its neighbours, up to 2^63 - 1.
        /// </summary>
        [Fact, CosmosPins("Service.IntegersOrderExactly")]
        public async Task IntegersOrderExactly()
        {
            await CosmosOutcomeHarness.Holds(Container("numbers"), "Service.IntegersOrderExactly");
        }

        /// <summary>
        /// A number held as no int64, a fraction or one past it, compares as its correctly rounded double, and against an
        /// int64 by value: at 0.1, 2^53 + 1, 1e22 and 2^63 as a double, each value a double rounds lies where its double does.
        /// </summary>
        [Fact, CosmosPins("Service.NumbersBeyondLongCompareAsDoubles")]
        public async Task NumbersBeyondLongCompareAsDoubles()
        {
            await CosmosOutcomeHarness.Holds(Container("numbers"), "Service.NumbersBeyondLongCompareAsDoubles", edges: CosmosOutcomeWitnesses.RoundingEdges);
        }

        // ── What the service accepts ──────────────────────────────────────────────────────────

        /// <summary>
        /// An <c>ORDER BY</c> over a path the indexing policy excludes is a 400 on Azure, <c>_etag</c> among them, which
        /// the default policy excludes; and the adapter's metadata, read from the container, refuses both.
        /// </summary>
        [Fact]
        public async Task AnOrderByOverAnExcludedPathFails()
        {
            var excluded = Container("excluded");
            var metadata = CosmosContainerMetadataReader.FromProperties((await excluded.ReadContainerAsync()).Resource);

            metadata.IsSortSupported([new("/x", false)]).Should().BeFalse("the policy excludes it");
            metadata.IsSortSupported([new("/y", false)]).Should().BeTrue();
            metadata.IsSortSupported([new("/_etag", false)]).Should().BeFalse("the default excludes it");

            var (_, refused) = await Run(excluded, new QueryDefinition("SELECT VALUE c.id FROM c ORDER BY c.x"));
            if (refused is null)
                Assert.Skip("This service orders by a path its policy excludes, as the emulator does; Azure refuses it.");

            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            await Refuses(excluded, "SELECT VALUE c.id FROM c ORDER BY c._etag");
            (await Run(excluded, new QueryDefinition("SELECT VALUE c.id FROM c ORDER BY c.y"))).Refused.Should().BeNull("an indexed path orders");
            (await Run(excluded, new QueryDefinition("SELECT VALUE MAX(c.x) FROM c"))).Refused.Should().BeNull("an aggregate over an excluded path scans");
        }

        /// <summary>
        /// A computed property orders where an included path names it and is a 400 where none does, as an excluded path
        /// is; the adapter reads the names and the policy and refuses the second.
        /// </summary>
        [Fact]
        public async Task AnUnindexedComputedPropertyFailsToOrder()
        {
            var computed = Container("computed");
            var properties = (await computed.ReadContainerAsync()).Resource;

            if (properties.ComputedProperties.Count == 0)
                Assert.Skip("This service drops computed properties on create, as the emulator does.");

            var metadata = CosmosContainerMetadataReader.FromProperties(properties);
            metadata.IsSortSupported([new("/cp_lower", false)]).Should().BeTrue();
            metadata.IsSortSupported([new("/cp_neg", false)]).Should().BeFalse();

            (await Rows(computed, "SELECT VALUE c.id FROM c ORDER BY c.cp_lower")).Should().Equal("P1", "P2", "P3");
            await Refuses(computed, "SELECT VALUE c.id FROM c ORDER BY c.cp_neg");
        }

        /// <summary>
        /// A key repeated is two keys to the service, and without a composite index it refuses them.
        /// </summary>
        [Fact]
        public async Task ARepeatedKeyNeedsACompositeIndex()
        {
            var (_, refused) = await Run(Container("strings"), new QueryDefinition("SELECT VALUE c.id FROM c ORDER BY c.a, c.a"));
            if (refused is null)
                Assert.Skip("This service accepts a multi-key ORDER BY with no composite index, as the emulator does.");

            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        /// <summary>
        /// <c>ORDER BY RANK</c> returns the best match first and refuses a direction, <c>ASC</c> or <c>DESC</c>.
        /// </summary>
        [Fact]
        public async Task RankTakesNoDirection()
        {
            var strings = Container("strings");

            var (ranked, unsupported) = await Run(strings, new QueryDefinition("SELECT VALUE c.id FROM c ORDER BY RANK FullTextScore(c.text, 'cosmos')"));
            if (unsupported is not null)
                Assert.Skip("This service does not rank by a full text score, as the emulator does not: " + unsupported.StatusCode);

            ranked!.Take(2).Should().Equal(new[] { "a", "B" }, "the best match first");

            foreach (var direction in new[] { "ASC", "DESC" })
                await Refuses(strings, $"SELECT VALUE c.id FROM c ORDER BY RANK FullTextScore(c.text, 'cosmos') {direction}");
        }

    }

}
