using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;


namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// The <c>ORDER BY</c> yardstick: every generated statement whose answer depends on an order is
    /// judged by whether Calcite's semantics allow the answer, not by whether it equals Calcite's own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The rule it holds the adapter to is the owner's:</b> an order goes to the service where the
    /// adapter can prove the answer allowable — ties free, no <c>ORDER BY</c> free, a <c>FETCH</c> free
    /// among tied rows — and nowhere else. The written corpus compares exact sequences, which is
    /// stricter than that on ties and is computed by a runtime that orders multi-key text by culture;
    /// here each answer is checked against (A0)–(A3) of <see cref="OrderAllowability"/>, with a
    /// comparator written from Calcite's Java semantics in the test and borrowed from nothing it
    /// judges.
    /// </para>
    /// <para>
    /// <b>The input is read in process.</b> R, the rows a sort is over, is the same statement with
    /// its <c>ORDER BY</c>, <c>OFFSET</c> and <c>FETCH</c> taken away, its keys selected beside its
    /// columns, and every pushdown rule excluded, as the corpus's oracle is. A pushdown that raises
    /// where Calcite answers fails. A statement whose R Calcite raises over is not judged, with one
    /// exception: an answer that shows its keys is held to its own order, since no input makes rows
    /// allowable whose keys, as the answer itself shows them, run against the <c>ORDER BY</c>.
    /// </para>
    /// <para>
    /// <b>What the service accepts is judged too, as Azure accepts it.</b> The emulator orders an
    /// excluded path and serves a multi-key <c>ORDER BY</c> with no composite index; Azure answers
    /// both with a 400, measured on the probe account. So every <c>ORDER BY</c> a plan sends is held
    /// to the indexing policy the container was created with: every key an indexed path, and every
    /// multi-key order served by a composite index in its directions or their exact reverse.
    /// </para>
    /// <para>
    /// <b>Three containers hold the same shapes.</b> <c>orders_plain</c> declares nothing;
    /// <c>orders_declared</c> declares types, bounds, <c>required</c> and an <c>enum</c>, and its
    /// metadata the composite indexes; <c>orders_ascii</c> declares the same and the characters of its
    /// strings, by JSON Schema <c>pattern</c>: a UUID, an identifier, and nothing at or above U+D800.
    /// Each declaration is kept by its documents, since a declaration is the caller's word and a
    /// container that broke it would test the word rather than the reasoning.
    /// </para>
    /// <para>
    /// <b>A failure names its smallest form and its family.</b> It is narrowed by dropping the page,
    /// then each key, then each conjunct, as the ternary logic gate narrows a predicate, but never into
    /// a smaller statement that is a finding of its own, and its family is read from the two rows it
    /// holds out of order: text either side of U+D800, the two nulls of a leading key, an integer
    /// written in [2^63, 2^64), as written or as the service prints it projected, a null placed where
    /// Calcite does not place it. An answer the CLR runtime itself gets wrong, where no order was
    /// pushed, is reported apart: that is <c>calcite-dotnet</c>'s, not the adapter's.
    /// </para>
    /// </remarks>
    public partial class CosmosDifferentialTests
    {

        /// <summary>
        /// How many items <see cref="EveryOrderIsOneCalciteAllows"/> generates, rotating over the
        /// three containers: <see cref="GateOrderedItems"/> where <c>COSMOS_ORDER_GATE=1</c>, and
        /// <see cref="DefaultOrderedItems"/> otherwise. A keyset item is three statements.
        /// </summary>
        static int OrderedItems => Environment.GetEnvironmentVariable("COSMOS_ORDER_GATE") == "1"
            ? GateOrderedItems
            : DefaultOrderedItems;

        const int GateOrderedItems = 1_000;

        /// <summary>
        /// The run a pull request pays for: the gate's first items, the generator drawing them in order
        /// from one seed, so that the default is a prefix of the gate as the ternary logic gate's is.
        /// </summary>
        const int DefaultOrderedItems = 200;

        const int OrderSeed = 20_261_016;

        // ── The containers ────────────────────────────────────────────────────────────────────

        /// <summary>The paths every pair of which has a composite index, in both direction patterns.</summary>
        static readonly string[] OrderIndexedPairs = ["/s", "/t", "/k", "/b", "/w", "/id", "/e"];

        static IEnumerable<(string First, string Second, bool SecondDescending)> OrderCompositePairs() => OrderIndexedPairs
            .SelectMany(first => OrderIndexedPairs
                .Where(second => first != second)
                .SelectMany(second => new[] { false, true }.Select(down => (first, second, down))));

        static CosmosCompositeIndex[] OrderCompositeIndexes() => OrderCompositePairs()
            .Select(p => new CosmosCompositeIndex([new CosmosCompositeIndexPath(p.First, false), new CosmosCompositeIndexPath(p.Second, p.SecondDescending)]))
            .ToArray();

        /// <summary>
        /// The indexing policy a container is created with: the service's default, which indexes every
        /// path but <c>_etag</c>, and the composite indexes where the metadata declares them.
        /// </summary>
        static IndexingPolicy OrderIndexingPolicy(bool composites)
        {
            var policy = new IndexingPolicy();
            policy.IncludedPaths.Add(new IncludedPath { Path = "/*" });
            policy.ExcludedPaths.Add(new ExcludedPath { Path = "/\"_etag\"/?" });

            if (composites)
                foreach (var (first, second, descending) in OrderCompositePairs())
                    policy.CompositeIndexes.Add(new Collection<CompositePath>
                    {
                        new() { Path = first, Order = CompositePathSortOrder.Ascending },
                        new() { Path = second, Order = descending ? CompositePathSortOrder.Descending : CompositePathSortOrder.Ascending },
                    });

            return policy;
        }

        /// <summary>
        /// What <c>orders_declared</c> declares: <c>s</c> and <c>b</c> present and never null,
        /// <c>t</c> and <c>k</c> nullable, <c>w</c> an integer with no bound, <c>d</c> a number within
        /// ±10^15, and <c>e</c> one of four strings either side of U+D800.
        /// </summary>
        const string OrdersDeclaredSchema = "{ \"type\": \"object\", \"required\": [\"s\", \"b\", \"e\", \"w\", \"d\"], \"properties\": { " +
            "\"s\": { \"type\": \"string\" }, \"t\": { \"type\": [\"string\", \"null\"] }, \"k\": { \"type\": [\"integer\", \"null\"] }, " +
            "\"b\": { \"type\": \"boolean\" }, \"w\": { \"type\": \"integer\" }, " +
            "\"d\": { \"type\": \"number\", \"minimum\": -1000000000000000, \"maximum\": 1000000000000000 }, " +
            "\"e\": { \"enum\": [\"a\", \"B\", \"\\uE000\", \"\\uD83D\\uDE00\"] }, \"g\": { \"type\": \"string\" }, \"at\": { \"type\": \"string\" } } }";

        /// <summary>The identifier the ASCII container's ids are declared to be.</summary>
        const string IdentifierPattern = "^[A-Za-z0-9_-]+$";

        /// <summary>A UUID in either case, which is how the ASCII container's <c>g</c> is declared.</summary>
        const string UuidPattern = "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$";

        /// <summary>Every character below U+D800, which is how its text is declared.</summary>
        const string BelowSurrogatesPattern = "^[\\\\u0000-\\\\uD7FF]*$";

        /// <summary>
        /// What <c>orders_ascii</c> declares: what <c>orders_declared</c> does, its <c>enum</c> below
        /// U+D800, and the characters of <c>id</c>, <c>s</c>, <c>t</c> and <c>g</c> by <c>pattern</c>.
        /// </summary>
        const string OrdersAsciiSchema = "{ \"type\": \"object\", \"required\": [\"s\", \"b\", \"e\", \"w\", \"d\"], \"properties\": { " +
            "\"id\": { \"type\": \"string\", \"pattern\": \"" + IdentifierPattern + "\" }, " +
            "\"s\": { \"type\": \"string\", \"pattern\": \"" + BelowSurrogatesPattern + "\" }, " +
            "\"t\": { \"type\": [\"string\", \"null\"], \"pattern\": \"" + BelowSurrogatesPattern + "\" }, \"k\": { \"type\": [\"integer\", \"null\"] }, " +
            "\"b\": { \"type\": \"boolean\" }, \"w\": { \"type\": \"integer\" }, " +
            "\"d\": { \"type\": \"number\", \"minimum\": -1000000000000000, \"maximum\": 1000000000000000 }, " +
            "\"e\": { \"enum\": [\"a\", \"B\", \"\\u00E9\", \"\\u4E00\"] }, \"g\": { \"type\": \"string\", \"pattern\": \"" + UuidPattern + "\" }, \"at\": { \"type\": \"string\" } } }";

        static CosmosContainerMetadata OrdersContainer(string name, string? schema) => schema is null
            ? new CosmosContainerMetadata(name, ["/category"])
            : new CosmosContainerMetadata(name, ["/category"], OrderCompositeIndexes())
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(schema)!));

        static readonly CosmosContainerMetadata OrdersPlain = OrdersContainer("orders_plain", null);

        static readonly CosmosContainerMetadata OrdersDeclared = OrdersContainer("orders_declared", OrdersDeclaredSchema);

        static readonly CosmosContainerMetadata OrdersAscii = OrdersContainer("orders_ascii", OrdersAsciiSchema);

        // ── The documents ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Strings either side of the line where code point order and UTF-16 order part, and the ones
        /// culture comparison mistakes: below U+D800 the two orders are one, U+E000 to U+FFFF sort below
        /// a supplementary character by code point and above it by code unit, and a soft hyphen or a
        /// combining accent is a character to both.
        /// </summary>
        static readonly string[] OrderStrings =
        [
            "", "a", "A", "B", "_", "1", "\u00E9", "e\u0301", "a\u00ADb", "ab", "a b",
            "a\uE000", "a\U0001F600", "\uD7FF", "\uE000", "\uFF21", "\uFFFD", "\uFFFF",
            "\U00010000", "\U0001F600", "\U0001F600a", "\U0010FFFF",
        ];

        /// <summary>The strings an id can be: every one of <see cref="OrderStrings"/> but the empty one.</summary>
        static readonly string[] OrderIds = OrderStrings.Where(s => s.Length > 0).ToArray();

        /// <summary>Strings below U+D800, as many as <see cref="OrderStrings"/>, for the ASCII container.</summary>
        static readonly string[] OrderLowStrings =
        [
            "", "a", "A", "B", "_", "1", "\u00E9", "e\u0301", "a\u00ADb", "ab", "a b",
            "a\uD7FF", "\uD7FF", "\u00FF", "\u0100", "\u4E00", "\u3042", "~", "\u00C5", "A\u030A", "\u212B", "Z",
        ];

        /// <summary>Identifiers, as many as <see cref="OrderIds"/>.</summary>
        static readonly string[] OrderIdentifiers = ["a", "A", "B", "_", "1", "a-b", "Z9", "x_1", "-", "ab", "AB", "b", "c", "z", "Z", "0", "9", "a_", "_a", "aa", "zz"];

        /// <summary>UUIDs, one value in two cases and one in mixed case among them.</summary>
        static readonly string[] OrderUuids =
        [
            "123e4567-e89b-12d3-a456-426614174000",
            "123E4567-E89B-12D3-A456-426614174000",
            "fffffff0-0000-0000-0000-000000000000",
            "00000000-0000-0000-8000-000000000000",
            "Abcdef01-2345-6789-abcd-ef0123456789",
            "7fffffff-ffff-ffff-ffff-ffffffffffff",
        ];

        /// <summary>Instants, at a second, a millisecond and below it, which Calcite reads to the millisecond.</summary>
        static readonly string[] OrderInstants =
        [
            "2024-01-01 00:00:00", "2024-01-01 00:00:00.001", "2024-01-01 00:00:00.0005",
            "2023-06-15 12:30:45.123", "2023-06-15 12:30:45.1234", "2025-12-31 23:59:59.999",
        ];

        /// <summary>
        /// The values of <c>v</c>, which nothing declares, written as raw JSON: every JSON type, and
        /// the numbers where an int64, a double and the service's printing of one part — 2^53 + 1, 2^63 - 1
        /// and the double 2^63, which the emulator prints projected otherwise than it holds it
        /// (<see cref="OrderJudge.Printings"/>).
        /// </summary>
        static readonly string[] OrderAnything =
        [
            "0", "-0.0", "1", "1.0", "1.5", "2147483647", "2147483648", "9007199254740992", "9007199254740993",
            "1152921504606846976", "1152921504606846977", "9223372036854775807", "9223372036854775808",
            "100000000000000001", "1e20", "\"30\"", "true", "false", "null", null!, "[]", "[1]", "{}", "{\"a\":1}",
        ];

        /// <summary>
        /// The integers of <c>w</c>, which is declared an integer and nothing more: 2^63 written whole is
        /// one. None fits an <c>INTEGER</c>, since <c>RETURNING BIGINT</c> raises over a stored integer
        /// that does — it asserts <c>java.lang.Long</c> and is handed an <c>Integer</c>
        /// (calcite-dotnet#120) — and the statement would not be judged.
        /// </summary>
        static readonly string[] OrderIntegers =
        [
            "2147483648", "-2147483649", "9007199254740992", "9007199254740993", "-9007199254740993", "1152921504606846976",
            "1152921504606846977", "9223372036854775807", "9223372036854775808", "100000000000000001",
        ];

        /// <summary>The fractions of <c>d</c>, none whole: <c>RETURNING DOUBLE</c> raises over a whole number.</summary>
        static readonly string[] OrderFractions = ["-2.5", "-0.5", "0.25", "1.5", "2.5", "3.75", "999999999999999.5", "-999999999999999.5"];

        /// <summary>The integers of <c>k</c>, a JSON null and nothing.</summary>
        static readonly string?[] OrderSmallIntegers = ["-1", "0", "1", "3", "10", "100", "null", null];

        const int OrderDocumentCount = 48;

        /// <summary>
        /// The documents of one container, by index: four logical partitions, each value of each path
        /// repeated across them so that ties exist, and ids unique within a partition and repeated
        /// across partitions, since that is all the service promises of an id.
        /// </summary>
        static string[] OrderDocuments(bool ascii)
        {
            var strings = ascii ? OrderLowStrings : OrderStrings;
            var ids = ascii ? OrderIdentifiers : OrderIds;
            var options = new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

            var documents = new string[OrderDocumentCount];
            for (var i = 0; i < OrderDocumentCount; i++)
            {
                using var buffer = new System.IO.MemoryStream();
                using (var json = new Utf8JsonWriter(buffer, options))
                {
                    json.WriteStartObject();
                    json.WriteString("id", ids[(5 * (i / 4) + 3 * (i % 4)) % ids.Length]);
                    json.WriteString("category", "o" + (i % 4));
                    json.WriteString("s", strings[(i * 5 + 1) % strings.Length]);

                    // t is a string, a JSON null, or nothing.
                    switch ((i * 7 + 3) % (strings.Length + 2))
                    {
                        case var n when n < strings.Length: json.WriteString("t", strings[n]); break;
                        case var n when n == strings.Length: json.WriteNull("t"); break;
                    }

                    Raw(json, "k", OrderSmallIntegers[(i * 3 + 1) % OrderSmallIntegers.Length]);
                    json.WriteBoolean("b", i % 3 == 1);
                    Raw(json, "v", OrderAnything[(i * 5 + 2) % OrderAnything.Length]);
                    Raw(json, "w", OrderIntegers[(i * 7 + 4) % OrderIntegers.Length]);
                    Raw(json, "d", OrderFractions[(i * 3 + 2) % OrderFractions.Length]);
                    json.WriteString("e", (ascii ? new[] { "a", "B", "\u00E9", "\u4E00" } : new[] { "a", "B", "\uE000", "\U0001F600" })[(i / 4 + i) % 4]);
                    json.WriteString("g", OrderUuids[(i * 5 + 3) % OrderUuids.Length]);
                    json.WriteString("at", OrderInstants[(i * 7 + 1) % OrderInstants.Length]);
                    json.WriteEndObject();
                }

                documents[i] = Encoding.UTF8.GetString(buffer.ToArray());
            }

            // Written in a permutation, so that no tie comes back in the order it was written by chance.
            return Enumerable.Range(0, OrderDocumentCount).Select(i => documents[i * 29 % OrderDocumentCount]).ToArray();

            static void Raw(Utf8JsonWriter json, string name, string? value)
            {
                if (value is null)
                    return;

                json.WritePropertyName(name);
                json.WriteRawValue(value);
            }
        }

        /// <summary>
        /// The documents planted beside each container's own, in two partitions: U+0000 alone, inside and leading, at
        /// <c>s</c> and <c>t</c>; where no pattern holds an id to an identifier, an id holding one; and where no pattern
        /// keeps text below U+D800, U+FDD0 alone, after a letter, before a <c>0</c> and after a U+0000, at <c>s</c>,
        /// <c>t</c> and an id. The emulator stores U+0000 as U+FDD0 <c>0</c>, above every unit from U+0001 to U+FDCF,
        /// where Calcite puts it least (<c>Service.StringOrderIsCodePoint</c>), and U+FDD0 as U+FDD0 <c>1</c>, and counts,
        /// cuts and searches those units: so a text order the plan proved or anchored over a path that may hold U+0000, and
        /// a string function over one that may hold either, is shown wrong here (<c>reports/emu-nul/spec.md</c>, D4 to
        /// D8). Apart from the generated documents, so that nothing the generator draws moves. Every other value is one the
        /// generated documents could hold, <c>w</c> past an <c>INTEGER</c> among them (<see cref="OrderIntegers"/>), so
        /// that no statement over them goes unjudged.
        /// </summary>
        static string[] OrderPlanted(bool ascii) =>
        [
            """{"id":"nul","category":"o0","s":"\u0000","t":"a\u0000","k":1,"b":true,"w":2147483648,"d":0.25,"e":"a","g":"123e4567-e89b-12d3-a456-426614174000","at":"2024-01-01 00:00:00"}""",
            """{"id":"nul1","category":"o1","s":"a\u0000b","t":"\u0000z","k":1,"b":false,"w":2147483648,"d":0.25,"e":"a","g":"123e4567-e89b-12d3-a456-426614174000","at":"2024-01-01 00:00:00"}""",
            .. ascii ? [] : new[]
            {
                """{"id":"a\u0000","category":"o2","s":"a\u0001","t":null,"k":1,"b":true,"w":2147483648,"d":0.25,"e":"a","g":"123e4567-e89b-12d3-a456-426614174000","at":"2024-01-01 00:00:00"}""",
                """{"id":"fdd0","category":"o0","s":"\uFDD0","t":"\u0000\uFDD0","k":1,"b":false,"w":2147483648,"d":0.25,"e":"a","g":"123e4567-e89b-12d3-a456-426614174000","at":"2024-01-01 00:00:00"}""",
                """{"id":"\uFDD00","category":"o1","s":"a\uFDD0","t":"\uFDD00","k":1,"b":true,"w":2147483648,"d":0.25,"e":"a","g":"123e4567-e89b-12d3-a456-426614174000","at":"2024-01-01 00:00:00"}""",
            },
        ];

        /// <summary>The strings the plant holds, which the planted pass compares with.</summary>
        static readonly string[] OrderPlantedStrings = ["\u0000", "a\u0000", "a\u0000b", "\u0000z", "a\u0001", "\uFDD0", "a\uFDD0", "\uFDD00", "\u0000\uFDD0"];

        /// <summary>
        /// One container of the yardstick: its metadata, the policy Azure would hold it to, the documents it is
        /// generated with, and those planted beside them (<see cref="OrderPlanted"/>).
        /// </summary>
        sealed record OrderContainer(CosmosContainerMetadata Metadata, IndexingPolicy Policy, string[] Documents, string[] Planted)
        {
            /// <summary>What the container is seeded with: its documents and the planted ones.</summary>
            public string[] Seeded { get; } = [.. Documents, .. Planted];

            public string Name => Metadata.Name;

            /// <summary>
            /// Every string the generated documents hold, which a comparison with a parameter is made over: the planted
            /// ones apart, so that the default run's statements stay those the floors were read over.
            /// </summary>
            public IReadOnlyList<string> Strings { get; } = Documents
                .SelectMany(d => JsonDocument.Parse(d).RootElement.EnumerateObject())
                .Where(p => p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString()!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            /// <summary>Each document by its partition key and id, which is what identifies a row.</summary>
            public IReadOnlyDictionary<(string, string), JsonElement> ById { get; } = Documents
                .Concat(Planted)
                .Select(d => JsonDocument.Parse(d).RootElement)
                .ToDictionary(d => (d.GetProperty("category").GetString()!, d.GetProperty("id").GetString()!));

            /// <summary>
            /// Every integer the container holds written in [2^63, 2^64), by the document and the property holding it,
            /// with the double it stands for: the one number that reads back two ways, and only on the emulator
            /// (<c>TODO.md</c>, section 7). The emulator keeps such an integer as written, and returns it so in a
            /// document read whole, but prints it projected as its double. Azure stores it as that double and prints it
            /// one way. Nothing else printed a number two ways where it was measured, Azure and the emulator's
            /// EN20260907: 2^53 + 1, 2^63 - 1, -2^63 - 1 and 2^64 each read back one way on both
            /// (<c>reports/verify-bytes.md</c> 1.1). How the service prints each projected is asked of it
            /// (<see cref="OrderJudge.Printings"/>).
            /// </summary>
            public IReadOnlyList<(string Category, string Id, string Property, decimal Value, double Stands)> Wide { get; } = Documents
                .Concat(Planted)
                .Select(d => JsonDocument.Parse(d).RootElement)
                .SelectMany(d => d.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.Number)
                    .Select(p => (Category: d.GetProperty("category").GetString()!, Id: d.GetProperty("id").GetString()!, Property: p.Name,
                        Value: decimal.TryParse(p.Value.GetRawText(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0m,
                        Stands: double.Parse(p.Value.GetRawText(), CultureInfo.InvariantCulture))))
                .Where(h => h.Value >= 9223372036854775808m && h.Value < 18446744073709551616m)
                .ToList();

            /// <summary>
            /// Every number the documents hold, as written, which no printing of one in <see cref="Wide"/> may be but
            /// that integer itself.
            /// </summary>
            public IReadOnlySet<decimal> Numbers { get; } = Documents
                .Concat(Planted)
                .SelectMany(d => JsonDocument.Parse(d).RootElement.EnumerateObject())
                .Where(p => p.Value.ValueKind == JsonValueKind.Number)
                .Select(p => decimal.Parse(p.Value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture))
                .ToHashSet();
        }

        static readonly OrderContainer[] OrderContainers =
        [
            new(OrdersPlain, OrderIndexingPolicy(composites: false), OrderDocuments(ascii: false), OrderPlanted(ascii: false)),
            new(OrdersDeclared, OrderIndexingPolicy(composites: true), OrderDocuments(ascii: false), OrderPlanted(ascii: false)),
            new(OrdersAscii, OrderIndexingPolicy(composites: true), OrderDocuments(ascii: true), OrderPlanted(ascii: true)),
        ];

        static IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>? _orderContainers;

        static readonly SemaphoreSlim _orderSeeding = new(1, 1);

        /// <summary>
        /// Seeds the three containers once, the first time the yardstick runs: the class's other tests
        /// never read them, and a run that does not ask for the yardstick does not pay for them.
        /// </summary>
        static async Task<IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)>> OrderContainersSeeded()
        {
            await _orderSeeding.WaitAsync();
            try
            {
                if (_orderContainers is null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                    var database = _client!.GetDatabase(DatabaseName);

                    var seeded = new List<(CosmosContainerMetadata, Container)>();
                    foreach (var container in OrderContainers)
                        seeded.Add((container.Metadata, await Seed(database, container.Name, container.Seeded, cts.Token, policy: container.Policy)));

                    _orderContainers = seeded;
                }

                return _orderContainers;
            }
            finally
            {
                _orderSeeding.Release();
            }
        }

        // ── The statements ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// An expression a statement orders by, the path it reads where it reads one as it is, and
        /// what kind of reading it is.
        /// </summary>
        sealed record OrderExpression(string Sql, string? Path, string Kind)
        {
            public override string ToString() => Sql;
        }

        /// <summary>One key of an <c>ORDER BY</c>: its expression, direction and placement as written.</summary>
        /// <param name="Expression">What it orders by.</param>
        /// <param name="Descending">Whether it is <c>DESC</c>.</param>
        /// <param name="NullsFirst">The placement written, or <c>null</c> for none, which is
        /// <c>NULLS LAST</c> ascending and <c>NULLS FIRST</c> descending.</param>
        sealed record OrderTerm(OrderExpression Expression, bool Descending, bool? NullsFirst)
        {
            public CalciteSortKey Key(int field) => new(field, Descending, NullsFirst ?? Descending);

            public string Sql(string target) => target + (Descending ? " DESC" : "") + (NullsFirst switch { true => " NULLS FIRST", false => " NULLS LAST", null => "" });
        }

        /// <summary>A conjunct of a <c>WHERE</c>, and the value its <c>?</c> is bound to where it has one.</summary>
        sealed record OrderConjunct(string Sql, bool Bound = false, object? Parameter = null)
        {
            public override string ToString() => Bound ? $"{Sql} [? = {OrderAllowability.Show(Parameter)}]" : Sql;
        }

        enum OrderForm
        {
            /// <summary><c>SELECT … ORDER BY … [OFFSET] [FETCH]</c>.</summary>
            Sort,

            /// <summary><c>SELECT DISTINCT keys … ORDER BY …</c>.</summary>
            Distinct,

            /// <summary>A subquery's <c>ORDER BY … FETCH</c>, read by a parent that asks no order.</summary>
            Inner,

            /// <summary><c>… UNION ALL … ORDER BY</c>.</summary>
            Union,

            Min,

            Max,

            /// <summary>A filter whose answer depends on how the service compares: its rows, exactly.</summary>
            Rows,
        }

        /// <summary>
        /// A generated statement, kept as its parts so that it can be rendered two ways — as written,
        /// and as the input R it is judged over — and narrowed.
        /// </summary>
        sealed record OrderDraft(OrderContainer Container, OrderForm Form, IReadOnlyList<OrderTerm> Terms, bool SelectsKeys, IReadOnlyList<OrderConjunct> Where, IReadOnlyList<OrderConjunct> Other, int Offset, int? Fetch, bool Keyset = false)
        {

            const string Identity = "c.\"id\", JSON_VALUE(c.\"DOC\", '$.category')";

            string Table => Container.Name;

            static string Filter(IReadOnlyList<OrderConjunct> where) => where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where.Select(w => "(" + w.Sql + ")"));

            string Page => (Offset > 0 ? $" OFFSET {Offset} ROWS" : "") + (Fetch is int f ? $" FETCH NEXT {f} ROWS ONLY" : "");

            string OrderBy(Func<int, OrderTerm, string> target) => Terms.Count == 0 ? "" : " ORDER BY " + string.Join(", ", Terms.Select((t, i) => t.Sql(target(i, t))));

            string Keys => string.Join(", ", Terms.Select(t => t.Expression.Sql));

            /// <summary>The values the statement's <c>?</c> are bound to, in the order they are written.</summary>
            public IReadOnlyList<object?> Parameters => Where.Concat(Other).Where(w => w.Bound).Select(w => w.Parameter).ToList();

            /// <summary>The statement as written.</summary>
            public string Sql => Form switch
            {
                OrderForm.Sort => $"SELECT {Identity}{(SelectsKeys ? ", " + Keys : "")} FROM {Table} AS c{Filter(Where)}{OrderBy((_, t) => t.Expression.Sql)}{Page}",
                OrderForm.Distinct => $"SELECT DISTINCT {Keys} FROM {Table} AS c{Filter(Where)}{OrderBy((i, _) => (i + 1).ToString(CultureInfo.InvariantCulture))}{Page}",
                OrderForm.Inner => $"SELECT x.\"id\", x.\"pk\" FROM (SELECT c.\"id\" AS \"id\", JSON_VALUE(c.\"DOC\", '$.category') AS \"pk\", " +
                    string.Join(", ", Terms.Select((t, i) => $"{t.Expression.Sql} AS \"k{i}\"")) + $" FROM {Table} AS c{Filter(Where)}{OrderBy((i, _) => $"\"k{i}\"")}{Page}) AS x",
                OrderForm.Union => $"{Branch(Where)} UNION ALL {Branch(Other)}{OrderBy((_, _) => "3")}{Page}",
                OrderForm.Min or OrderForm.Max => $"SELECT {(Form == OrderForm.Min ? "MIN" : "MAX")}({Keys}) FROM {Table} AS c{Filter(Where)}",
                _ => $"SELECT {Identity} FROM {Table} AS c{Filter(Where)}",
            };

            /// <summary>One side of a union: a row's identity and its one key.</summary>
            string Branch(IReadOnlyList<OrderConjunct> where) =>
                $"SELECT c.\"id\" AS \"id\", JSON_VALUE(c.\"DOC\", '$.category') AS \"pk\", {Keys} AS \"k\" FROM {Table} AS c{Filter(where)}";

            /// <summary>R: what the statement orders, read in process, its keys beside its columns.</summary>
            public string InputSql => Form switch
            {
                OrderForm.Sort or OrderForm.Inner => $"SELECT {Identity}{(SelectsKeys && Form == OrderForm.Sort ? ", " + Keys : "")}{(Terms.Count > 0 ? ", " + Keys : "")} FROM {Table} AS c{Filter(Where)}",
                OrderForm.Distinct => $"SELECT DISTINCT {Keys} FROM {Table} AS c{Filter(Where)}",
                OrderForm.Union => $"{Branch(Where)} UNION ALL {Branch(Other)}",
                OrderForm.Min or OrderForm.Max => $"SELECT {Keys} FROM {Table} AS c{Filter(Where)}",
                _ => Sql,
            };

            /// <summary>How many leading columns of R the answer's rows hold.</summary>
            public int Width => Form switch
            {
                OrderForm.Sort => 2 + (SelectsKeys ? Terms.Count : 0),
                OrderForm.Inner or OrderForm.Rows => 2,
                OrderForm.Distinct => Terms.Count,
                OrderForm.Union => 3,
                _ => 1,
            };

            /// <summary>The collation, over R's columns.</summary>
            public IReadOnlyList<CalciteSortKey> Collation => Form switch
            {
                OrderForm.Distinct => Terms.Select((t, i) => t.Key(i)).ToList(),
                OrderForm.Union => [Terms[0].Key(2)],
                OrderForm.Rows => [],
                _ => Terms.Select((t, i) => t.Key(Width + i)).ToList(),
            };

            /// <summary>
            /// The collation over the answer's own columns, where the answer shows every key: a sort that
            /// selects its keys, a <c>DISTINCT</c> and a union; otherwise <c>null</c>.
            /// </summary>
            public IReadOnlyList<CalciteSortKey>? Shown => Form switch
            {
                OrderForm.Sort when SelectsKeys && Terms.Count > 0 => Terms.Select((t, i) => t.Key(2 + i)).ToList(),
                OrderForm.Distinct => Collation,
                OrderForm.Union => Collation,
                _ => null,
            };

            /// <summary>Whether R's first two columns are a row's identity, its id and partition key.</summary>
            public bool Identified => Form is OrderForm.Sort or OrderForm.Inner or OrderForm.Union or OrderForm.Rows;

            /// <summary>
            /// The smaller statements a failure is narrowed through, in the order they are asked: the
            /// page dropped, then each key, then each conjunct.
            /// </summary>
            public IEnumerable<OrderDraft> Smaller()
            {
                if ((Offset > 0 || Fetch is not null) && Form != OrderForm.Inner)
                    yield return this with { Offset = 0, Fetch = null };

                if (Terms.Count > 1)
                    for (var i = 0; i < Terms.Count; i++)
                        yield return this with { Terms = Terms.Where((_, j) => j != i).ToList() };

                for (var i = 0; i < Where.Count; i++)
                    if (Form != OrderForm.Rows || Where.Count > 1)
                        yield return this with { Where = Where.Where((_, j) => j != i).ToList() };

                for (var i = 0; i < Other.Count; i++)
                    yield return this with { Other = Other.Where((_, j) => j != i).ToList() };
            }

            public override string ToString() => Sql + (Parameters.Count > 0 ? "  [" + string.Join(", ", Parameters.Select(OrderAllowability.Show)) + "]" : "");

        }

        /// <summary>
        /// Draws statements: the forms whose answers depend on an order, over keys of every reading the
        /// adapter has, each with a direction, a placement and sometimes a page.
        /// </summary>
        sealed class OrderGenerator(Random random)
        {

            static OrderExpression Text(string path) => new($"JSON_VALUE(c.\"DOC\", '$.{path}')", path, "text");

            static readonly OrderExpression Id = new("c.\"id\"", "id", "id");

            /// <summary>
            /// Every key: text accessors, every <c>RETURNING</c> reading, the service's own properties,
            /// monotone and other computed keys, casts to <c>UUID</c> and <c>TIMESTAMP</c>, a JSON
            /// fragment, and the promoted column. The common ones twice, to be asked about twice as often.
            /// </summary>
            static readonly OrderExpression[] Keys =
            [
                Text("s"), Text("s"), Text("t"), Text("t"), Text("e"), Text("v"), Text("g"),
                Id, Id,
                new("c.\"_etag\"", "_etag", "etag"),
                new("c.\"_ts\"", "_ts", "timestamp"),
                new("JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)", "k", "integer"),
                new("JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)", "k", "integer"),
                new("JSON_VALUE(c.\"DOC\", '$.w' RETURNING BIGINT)", "w", "bigint"),
                new("JSON_VALUE(c.\"DOC\", '$.w' RETURNING BIGINT)", "w", "bigint"),
                new("JSON_VALUE(c.\"DOC\", '$.d' RETURNING DOUBLE)", "d", "double"),
                new("JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN)", "b", "boolean"),
                new("(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER) + 1)", null, "monotone"),
                new("-JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)", null, "monotone"),
                new("CAST(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER) AS DOUBLE)", null, "monotone"),
                new("CAST(JSON_VALUE(c.\"DOC\", '$.s') AS VARCHAR(2))", null, "monotone"),
                new("COALESCE(JSON_VALUE(c.\"DOC\", '$.t'), '')", null, "monotone"),
                new("MOD(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER), 3)", null, "computed"),
                new("UPPER(JSON_VALUE(c.\"DOC\", '$.s'))", null, "computed"),
                new("CHAR_LENGTH(JSON_VALUE(c.\"DOC\", '$.s'))", null, "computed"),
                new("CAST(JSON_VALUE(c.\"DOC\", '$.g') AS UUID)", null, "cast"),
                new("CAST(JSON_VALUE(c.\"DOC\", '$.at') AS TIMESTAMP)", null, "cast"),
                new("JSON_QUERY(c.\"DOC\", '$.v')", null, "json"),
            ];

            /// <summary>Keys no document holds a null at, which a keyset can page by.</summary>
            static readonly OrderExpression[] Present = [Text("s"), Id, Text("e")];

            static readonly OrderExpression[] TextOperands = [Text("s"), Text("t"), Text("e"), Text("v"), Id];

            /// <summary>Literals under the default charset, which holds nothing at or above U+0100.</summary>
            static readonly string[] TextLiterals = ["a", "B", "ab", "_", "1", "\u00E9", "30", "true", "a b"];

            static readonly string[] Numbers = ["JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)", "JSON_VALUE(c.\"DOC\", '$.w' RETURNING BIGINT)"];

            static readonly string[] NumberLiterals = ["0", "3", "2147483648", "9007199254740993", "1152921504606846976"];

            /// <summary>What the ternary logic gate's generator may say of these containers, one connective deep.</summary>
            static readonly Vocabulary Words = new(
                "",
                [],
                ["JSON_VALUE(c.\"DOC\", '$.s')", "JSON_VALUE(c.\"DOC\", '$.t')", "JSON_VALUE(c.\"DOC\", '$.e')", "JSON_VALUE(c.\"DOC\", '$.v')", "c.\"id\"", "CAST(c.\"$.category\" AS VARCHAR)"],
                ["JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)"],
                ["a", "B", "ab", "_", "1", "\u00E9", "30", "true", "o1"],
                ["0", "1", "3", "10"],
                ["a%", "%b", "_", "%"]);

            readonly PredicateGenerator _predicates = new(random, depth: 1);

            T Pick<T>(IReadOnlyList<T> items) => items[random.Next(items.Count)];

            static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

            public OrderDraft Next(OrderContainer container) => random.Next(21) switch
            {
                20 => Led(container),
                < 9 => Sort(container, OrderForm.Sort, Count(3)),
                9 or 10 => Sort(container, OrderForm.Distinct, Count(2)),
                11 => Inner(container),
                12 or 13 => Sort(container, OrderForm.Union, 1) with { Other = Conjuncts(1, 1, []) },
                14 => Extreme(container, OrderForm.Min),
                15 => Extreme(container, OrderForm.Max),
                16 => new OrderDraft(container, OrderForm.Sort, [new(Pick(Present), random.Next(2) == 0, null)], true, [], [], 0, 3, Keyset: true),
                17 => new OrderDraft(container, OrderForm.Rows, [], false, [Bound(Pick(TextOperands).Sql, random.Next(2) == 0 ? ">" : "<")], [], 0, null),
                18 => new OrderDraft(container, OrderForm.Rows, [], false, [new($"{Pick(TextOperands).Sql} {(random.Next(2) == 0 ? ">" : "<=")} {Pick(TextOperands).Sql}")], [], 0, null),
                _ => Pinned(container),
            };

            /// <summary>
            /// The planted pass over one container, fixed and in order: a sort and a keyset either way, <c>MIN</c> and
            /// <c>MAX</c> over each text key, each text operand against a parameter either way, and text against text
            /// (forms 14 to 18, and the sorts they stand beside). The parameters are the planted values and a few of
            /// the generated strings around them, not every one of <see cref="OrderContainer.Strings"/>, to keep the
            /// pass to a few hundred statements.
            /// </summary>
            public static IEnumerable<OrderDraft> Planted(OrderContainer container)
            {
                string[] values = [.. OrderPlantedStrings, "", "a", "b", "\uE000", "\U0001F600"];
                OrderExpression[] keys = [Text("s"), Text("t"), Id];

                foreach (var key in keys)
                    foreach (var descending in new[] { false, true })
                        foreach (var fetch in new int?[] { null, 3 })
                            yield return new OrderDraft(container, OrderForm.Sort, [new(key, descending, null)], true, [], [], 0, fetch);

                foreach (var key in Present)
                    foreach (var descending in new[] { false, true })
                        yield return new OrderDraft(container, OrderForm.Sort, [new(key, descending, null)], true, [], [], 0, 3, Keyset: true);

                foreach (var key in keys.Append(Text("e")))
                    foreach (var form in new[] { OrderForm.Min, OrderForm.Max })
                        yield return new OrderDraft(container, form, [new(key, false, null)], false, [], [], 0, null);

                foreach (var operand in TextOperands)
                    foreach (var comparison in new[] { ">", "<" })
                        foreach (var value in values)
                            yield return new OrderDraft(container, OrderForm.Rows, [], false, [new($"{operand.Sql} {comparison} ?", true, value)], [], 0, null);

                foreach (var (left, right) in new[] { (Text("s"), Text("t")), (Text("t"), Text("s")), (Text("s"), Id), (Id, Text("t")) })
                    foreach (var comparison in new[] { ">", "<=" })
                        yield return new OrderDraft(container, OrderForm.Rows, [], false, [new($"{left.Sql} {comparison} {right.Sql}")], [], 0, null);
            }

            /// <summary>A subquery's sort, which only a page keeps: Calcite drops one with none.</summary>
            OrderDraft Inner(OrderContainer container)
            {
                var inner = Sort(container, OrderForm.Inner, Count(2));
                return inner.Fetch is null ? inner with { Fetch = random.Next(1, 5) } : inner;
            }

            /// <summary>
            /// A sort led by a key that is null in one document and absent in the next, under the
            /// service's own placement, before a key every document holds: Calcite ties the two nulls,
            /// and only the second key may order them.
            /// </summary>
            OrderDraft Led(OrderContainer container)
            {
                var descending = random.Next(2) == 0;
                var nullable = random.Next(2) == 0 ? Text("t") : new OrderExpression("JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)", "k", "integer");
                var unique = random.Next(2) == 0 ? Id : Text("s");
                int? fetch = random.Next(2) == 0 ? random.Next(1, 5) : null;

                return new OrderDraft(container, OrderForm.Sort, [new(nullable, descending, descending == false), new(unique, random.Next(2) == 0, null)], random.Next(2) == 0, [], [], 0, fetch);
            }

            /// <summary>A sort led by the promoted column, which a filter pins to one value.</summary>
            OrderDraft Pinned(OrderContainer container)
            {
                var sort = Sort(container, OrderForm.Sort, 1);
                return sort with
                {
                    Terms = [new(new("c.\"$.category\"", "category", "variant"), false, null), .. sort.Terms],
                    Where = [new("c.\"$.category\" = 'o1'"), .. sort.Where],
                };
            }

            int Count(int most) => most == 1 ? 1 : random.NextDouble() switch { < 0.5 => 1, < 0.85 => 2, _ => Math.Min(3, most) };

            OrderDraft Sort(OrderContainer container, OrderForm form, int count)
            {
                var terms = new List<OrderTerm>();
                while (terms.Count < count)
                {
                    var key = Pick(Keys);
                    if (terms.Any(t => t.Expression.Sql == key.Sql))
                        continue;

                    terms.Add(new OrderTerm(key, random.Next(2) == 0, random.Next(4) switch { 0 => true, 1 => false, _ => null }));
                }

                var offset = random.Next(3) == 0 ? random.Next(1, 5) : 0;
                int? fetch = random.Next(2) == 0 ? random.Next(0, 5) : null;

                return new OrderDraft(container, form, terms, random.Next(2) == 0, Conjuncts(0, 2, terms), [], offset, fetch);
            }

            OrderDraft Extreme(OrderContainer container, OrderForm form)
            {
                var key = Pick(Keys.Where(k => k.Kind is not ("json" or "variant")).Append(Id).Append(new("c.\"_etag\"", "_etag", "etag")).ToList());
                return new OrderDraft(container, form, [new OrderTerm(key, false, null)], false, Conjuncts(0, 1, []), [], 0, null);
            }

            /// <summary>A conjunct comparing an operand with a parameter bound to a string of any character.</summary>
            OrderConjunct Bound(string operand, string comparison) => new($"{operand} {comparison} ?", true, Pick(OrderStrings));

            /// <summary>
            /// Between <paramref name="least"/> and <paramref name="most"/> conjuncts, over the keys
            /// half the time: a null test, an equality, a membership, a range against a literal or a
            /// parameter, a <c>LIKE</c>, a partition pinned, a number's range, a boolean, or the ternary
            /// logic gate's predicate.
            /// </summary>
            List<OrderConjunct> Conjuncts(int least, int most, IReadOnlyList<OrderTerm> terms)
            {
                var count = random.Next(least, most + 1);
                var conjuncts = new List<OrderConjunct>();

                for (var i = 0; i < count; i++)
                {
                    var text = terms.Count > 0 && random.Next(2) == 0 && terms[random.Next(terms.Count)].Expression is { Kind: "text" or "id" } key ? key.Sql : Pick(TextOperands).Sql;
                    var any = terms.Count > 0 && random.Next(2) == 0 ? terms[random.Next(terms.Count)].Expression.Sql : text;

                    conjuncts.Add(random.Next(10) switch
                    {
                        0 => new($"{any} IS NOT NULL"),
                        1 => new($"{text} = {Quote(Pick(TextLiterals))}"),
                        2 => new($"{text} IN ({Quote(Pick(TextLiterals))}, {Quote(Pick(TextLiterals))})"),
                        3 => new($"{text} > {Quote(Pick(TextLiterals))}"),
                        4 => Bound(text, random.Next(2) == 0 ? ">" : "<"),
                        5 => new($"{text} LIKE 'a%'"),
                        6 => new($"c.\"$.category\" = '{Pick(new[] { "o0", "o1", "o2", "o3" })}'"),
                        7 => new($"{Pick(Numbers)} > {Pick(NumberLiterals)}"),
                        8 => new(random.Next(2) == 0 ? "JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN)" : "NOT JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN)"),
                        _ => new(_predicates.Next(Words).Sql),
                    });
                }

                return conjuncts;
            }

        }

        // ── The judgement ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// What one statement came to.
        /// </summary>
        /// <param name="Draft">The statement.</param>
        /// <param name="Judged">Whether it was judged: <c>false</c> where Calcite raises over its input,
        /// or its answer could not be matched to it.</param>
        /// <param name="Failure">What is wrong, or <c>null</c>.</param>
        /// <param name="Family">The family a failure belongs to.</param>
        /// <param name="Runtime">Whether the failure is the CLR runtime's own: the service was handed no
        /// order, and the answer holds the right rows in an order the runtime chose.</param>
        /// <param name="Sent">What the plan sent the service.</param>
        /// <param name="Answer">The rows the pushed plan answered, which a keyset's next page is bound
        /// from.</param>
        sealed record OrderJudgement(OrderDraft Draft, bool Judged, string? Failure, string? Family, bool Runtime, IReadOnlyList<string> Sent, IReadOnlyList<object?[]>? Answer)
        {
            public bool Failed => Judged && Failure is not null && Runtime == false;

            /// <summary>Whether the service was handed an order: a sort or an extreme.</summary>
            public bool Pushed => Sent.Any(s => s.Contains(" ORDER BY ", StringComparison.Ordinal) || ExtremeSent.IsMatch(s));

            /// <summary>
            /// Whether the failure is a finding of its own, held apart: one of <see cref="Findings"/>, where the
            /// service was handed no order.
            /// </summary>
            public bool Finding => Failed && Pushed == false && Findings.Contains(Family ?? "");
        }

        static readonly Regex ExtremeSent = new(@"\b(MIN|MAX)\(", RegexOptions.Compiled);

        /// <summary>A top-level accessor in a generated statement.</summary>
        static readonly Regex Accessor = new(@"'\$\.(?<path>[A-Za-z_]+)'", RegexOptions.Compiled);

        /// <summary>
        /// The service's one pushed string function that counts code points where Calcite counts UTF-16 units, on the
        /// emulator alone: <c>INDEX_OF</c>, which Azure counts in units (<c>Service.IndexOfCountsUnits</c>). <c>LENGTH</c>,
        /// <c>SUBSTRING</c>, <c>LEFT</c> and <c>RIGHT</c> were here, and push now only where no string they count holds a
        /// surrogate (<c>CosmosStringFunctions</c>), so a difference one of them makes is a failure like any other.
        /// </summary>
        static readonly Regex CodePointFunctions = new(@"\bINDEX_OF\(", RegexOptions.Compiled);

        static readonly Regex OrderBySent = new(@" ORDER BY (?!RANK )(?<items>.*?)(?= OFFSET |$)", RegexOptions.Compiled);

        static readonly Regex PathSent = new(@"^c(?<segment>\.[A-Za-z_][A-Za-z0-9_]*|\[""[^""]*""\])+$", RegexOptions.Compiled);

        /// <summary>
        /// Holds every <c>ORDER BY</c> a plan sends to what Azure accepts under a container's indexing
        /// policy, and describes the first it refuses, or returns <c>null</c>.
        /// </summary>
        /// <remarks>
        /// Measured on the probe account: an <c>ORDER BY</c> over a path the policy excludes is a 400,
        /// <c>/"_etag"/?</c> being excluded by default; an expression is a 400; and so is any multi-key
        /// order, a repeated key included, that no composite index serves in its directions or their
        /// exact reverse. The emulator accepts all three.
        /// </remarks>
        static string? Acceptance(IEnumerable<string> sent, IndexingPolicy policy)
        {
            foreach (var statement in sent)
                foreach (Match order in OrderBySent.Matches(statement))
                {
                    var keys = new List<(string Path, bool Descending)>();

                    foreach (var item in order.Groups["items"].Value.Split(", "))
                    {
                        var descending = item.EndsWith(" DESC", StringComparison.Ordinal);
                        var expression = item.EndsWith(" DESC", StringComparison.Ordinal) || item.EndsWith(" ASC", StringComparison.Ordinal) ? item[..item.LastIndexOf(' ')] : item;

                        var path = PathSent.Match(expression);
                        if (path.Success == false)
                            return $"excluded path: an ORDER BY over an expression, {expression}, which the service refuses";

                        var policyPath = string.Concat(path.Groups["segment"].Captures.Select(c => "/" + c.Value.TrimStart('.').Trim('[', ']', '"')));
                        if (policy.ExcludedPaths.Select(e => e.Path.Replace("\"", "")).Any(e => Covers(e, policyPath)))
                            return $"excluded path: an ORDER BY over {policyPath}, which the indexing policy excludes: a 400 on Azure";

                        keys.Add((policyPath, descending));
                    }

                    if (keys.Count > 1 && policy.CompositeIndexes.Any(index => Serves(index, keys)) == false)
                        return $"composite index: an ORDER BY over {string.Join(", ", keys.Select(k => k.Path + (k.Descending ? " DESC" : "")))} that no composite index serves: a 400 on Azure";
                }

            return null;

            static bool Covers(string pattern, string path) =>
                pattern.EndsWith("/?", StringComparison.Ordinal) ? pattern[..^2] == path
                : pattern.EndsWith("/*", StringComparison.Ordinal) && (pattern[..^2] == path || path.StartsWith(pattern[..^2] + "/", StringComparison.Ordinal));

            static bool Serves(Collection<CompositePath> index, List<(string Path, bool Descending)> keys)
            {
                if (index.Count != keys.Count)
                    return false;

                for (var i = 0; i < keys.Count; i++)
                    if (index[i].Path != keys[i].Path)
                        return false;

                bool Same(int i) => (index[i].Order == CompositePathSortOrder.Descending) == keys[i].Descending;
                return Enumerable.Range(0, keys.Count).All(Same) || Enumerable.Range(0, keys.Count).All(i => Same(i) == false);
            }
        }

        /// <summary>
        /// Runs and judges statements over the yardstick's containers, asking each statement of each
        /// once however often it comes up — the generator repeats itself, and narrowing asks again.
        /// </summary>
        sealed class OrderJudge(IReadOnlyList<(CosmosContainerMetadata Metadata, Container Container)> containers)
        {

            readonly ConcurrentDictionary<string, Lazy<Task<(List<object?[]>? Rows, Exception? Raised, IReadOnlyList<string> Sent)>>> _runs = new();

            readonly ConcurrentDictionary<string, Lazy<Task<OrderJudgement>>> _judged = new();

            public int Statements => _runs.Count;

            Task<(List<object?[]>? Rows, Exception? Raised, IReadOnlyList<string> Sent)> Execute(string sql, bool pushdown, IReadOnlyList<object?> parameters)
            {
                var key = (pushdown ? "pushed " : "input ") + sql + " | " + string.Join(", ", parameters.Select(OrderAllowability.Show));
                return _runs.GetOrAdd(key, _ => new(async () =>
                {
                    var sent = new List<string>();
                    try
                    {
                        var rows = await Run(sql, pushdown, sent, containers, parameters);
                        return (rows.Select(r => r as object?[] ?? [r]).ToList(), null, sent);
                    }
                    catch (Exception e) when (e is not Xunit.Sdk.SkipException)
                    {
                        return (null, e, sent);
                    }
                })).Value;
            }

            public Task<OrderJudgement> Judge(OrderDraft draft) => _judged.GetOrAdd(draft.ToString(), _ => new(() => JudgeCore(draft))).Value;

            /// <summary>
            /// Whether the service the yardstick runs on counts code points in <c>INDEX_OF</c>, as the emulator does,
            /// where Azure counts UTF-16 units as Calcite does (<c>Service.IndexOfCountsUnits</c>): asked once, of
            /// <c>b</c> in <c>a</c>U+1F600<c>b</c>, which is 2 on such a service and 3 on Azure.
            /// </summary>
            Task<bool> IndexOfCountsCodePoints => _indexOfCountsCodePoints.Value;

            readonly Lazy<Task<bool>> _indexOfCountsCodePoints = new(async () =>
            {
                var query = new QueryDefinition("SELECT VALUE INDEX_OF(@s, \"b\")").WithParameter("@s", "a\U0001F600b");
                using var iterator = containers[0].Container.GetItemQueryIterator<int>(query);
                while (iterator.HasMoreResults)
                    foreach (var position in await iterator.ReadNextAsync())
                        return position == 2;

                throw new InvalidOperationException("INDEX_OF answered nothing.");
            });

            /// <summary>
            /// The integers a container holds written in [2^63, 2^64) (<see cref="OrderContainer.Wide"/>), each by its
            /// value and by the service's printing of it projected, to the double both stand for. Asked once a
            /// container, before anything is judged, of every document and property holding one, in the shape the
            /// adapter projects a path in, since releases print it otherwise: EN20260907 prints 2^63 as another
            /// integer, 9223372036854775800, and EN20261019 and EN20261123 as Azure prints the double,
            /// 9.223372036854776E+18. A printing that stands for another double, or that is another number the
            /// documents hold as written, cannot be read as the integer's, and fails the yardstick; so do two
            /// integers that stand for one double.
            /// </summary>
            public Task<IReadOnlyDictionary<decimal, double>> Printings(OrderContainer container) =>
                _printings.GetOrAdd(container.Name, _ => new(() => PrintingsOf(container))).Value;

            readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<decimal, double>>>> _printings = new();

            async Task<IReadOnlyDictionary<decimal, double>> PrintingsOf(OrderContainer container)
            {
                var printings = container.Wide.DistinctBy(w => w.Value).ToDictionary(w => w.Value, w => w.Stands);
                if (container.Wide.Count == 0)
                    return printings;

                // Read as the double it stands for, an integer is told from another only where they stand for two.
                if (printings.GroupBy(p => p.Value).FirstOrDefault(g => g.Count() > 1) is { } shared)
                    throw new InvalidOperationException($"{container.Name} holds {string.Join(" and ", shared.Select(p => p.Key))}, which stand for one double and would read as one.");

                // One column a property, projected as the adapter projects a path, and read through the stream so that
                // each printing is the text the service sent.
                var properties = container.Wide.Select(w => w.Property).Distinct(StringComparer.Ordinal).ToList();
                var columns = string.Concat(properties.Select((p, i) => $", \"p{i}\": (IS_PRIMITIVE(c[{JsonSerializer.Serialize(p)}]) ? c[{JsonSerializer.Serialize(p)}] : null)"));
                var query = new QueryDefinition($"SELECT VALUE {{ \"category\": c.category, \"id\": c.id{columns} }} FROM c");

                var projected = new Dictionary<(string, string), JsonElement>();
                using (var feed = containers.Single(c => c.Metadata.Name == container.Name).Container.GetItemQueryStreamIterator(query))
                    while (feed.HasMoreResults)
                    {
                        using var response = (await feed.ReadNextAsync()).EnsureSuccessStatusCode();
                        using var page = await JsonDocument.ParseAsync(response.Content);
                        foreach (var document in page.RootElement.GetProperty("Documents").EnumerateArray())
                            projected[(document.GetProperty("category").GetString()!, document.GetProperty("id").GetString()!)] = document.Clone();
                    }

                var asked = new List<string>();
                foreach (var wide in container.Wide)
                {
                    var printed = projected.TryGetValue((wide.Category, wide.Id), out var held) && held.TryGetProperty("p" + properties.IndexOf(wide.Property), out var value) ? value : default;
                    var printing = printed.ValueKind == JsonValueKind.Undefined ? "nothing" : printed.GetRawText();
                    var stands = printed.ValueKind == JsonValueKind.Number ? double.Parse(printing, CultureInfo.InvariantCulture) : double.NaN;
                    var n = stands == wide.Stands ? decimal.Parse(printing, NumberStyles.Float, CultureInfo.InvariantCulture) : 0m;

                    var why = stands != wide.Stands ? "no printing of the double it stands for, " + wide.Stands.ToString("R", CultureInfo.InvariantCulture)
                        : n != wide.Value && container.Numbers.Contains(n) ? "another number the documents hold as written, which no reading can tell from it"
                        : null;

                    if (why is not null)
                        throw new InvalidOperationException($"{container.Name}'s document {OrderAllowability.Escape(wide.Id)} in {OrderAllowability.Escape(wide.Category)} " +
                            $"holds {wide.Value} at {wide.Property}, which the service printed projected as {printing}: {why}.");

                    printings[n] = wide.Stands;
                    asked.Add($"{wide.Value} as {printing}");
                }

                Log($"orders: {container.Name} prints projected {string.Join(", ", asked.Distinct(StringComparer.Ordinal))}");
                return printings;
            }

            async Task<OrderJudgement> JudgeCore(OrderDraft draft)
            {
                var parameters = draft.Parameters;
                var pushed = await Execute(draft.Sql, pushdown: true, parameters);
                var input = await Execute(draft.InputSql, pushdown: false, parameters);

                if (input.Raised is Exception raised)
                {
                    // An answer that shows its keys is held to its own order even so: no input makes
                    // rows allowable whose keys, as the answer itself shows them, run against the ORDER
                    // BY. That is what judges 2^63 stored as a double, which a whole document carries as
                    // written and Calcite's BIGINT cannot read, while a projection of it is printed as
                    // another integer where the service prints it so, and ordered by the double.
                    if (pushed.Rows is { } rows && draft.Shown is { } shown
                        && OrderAllowability.Judge(rows, rows, draft.Width, shown, 0, null, ordered: true) is { Failed: true } own)
                    {
                        var judged = new OrderJudgement(draft, true, "out of its own order, where Calcite raises over the input: " + own.Failure, OwnFamily(await Printings(draft.Container), own, shown), false, pushed.Sent, rows);
                        return judged.Pushed ? judged : judged with { Family = Runtime, Runtime = true };
                    }

                    return new(draft, false, "Calcite raises over the input: " + raised.Message.Split('\n')[0], null, false, pushed.Sent, null);
                }

                if (pushed.Raised is Exception failed)
                {
                    // Calcite may raise over the statement where it answers its input: a VARIANT key under
                    // two keys is not comparable. Any outcome refines that.
                    var oracle = await Execute(draft.Sql, pushdown: false, parameters);
                    if (oracle.Raised is not null)
                        return new(draft, false, "Calcite raises over the statement: " + oracle.Raised.Message.Split('\n')[0], null, false, pushed.Sent, null);

                    return new(draft, true, "the pushdown failed to run: " + failed.Message.Split('\n')[0], "the pushdown failed to run", false, pushed.Sent, null);
                }

                var policy = OrderContainers.Single(c => c.Name == draft.Container.Name).Policy;
                var refused = Acceptance(pushed.Sent, policy);

                var verdict = Verdict(draft, input.Rows!, pushed.Rows!);
                if (verdict.Judged == false && refused is null)
                    return new(draft, false, verdict.Reason, null, false, pushed.Sent, pushed.Rows);

                if (refused is not null)
                    return new(draft, true, refused + (verdict.Failed ? "; and " + verdict.Failure : ""), refused[..refused.IndexOf(':')], false, pushed.Sent, pushed.Rows);

                if (verdict.Failed == false)
                    return new(draft, true, null, null, false, pushed.Sent, pushed.Rows);

                var judgement = new OrderJudgement(draft, true, verdict.Failure, null, false, pushed.Sent, pushed.Rows);

                // Where the service was handed no order and the answer holds the right rows, the order
                // is the CLR runtime's: multi-key text by culture, or NaN first. A window of the wrong
                // rows is the runtime's only where the same statement unpaged holds the right ones; one a
                // filter beneath it lost rows from is the filter's.
                if (judgement.Pushed == false && IsOrderOnly(verdict))
                {
                    if (verdict.Failure!.StartsWith("(A3)", StringComparison.Ordinal) == false || draft.Form == OrderForm.Inner
                        || await Judge(draft with { Offset = 0, Fetch = null }) is { Failed: false })
                        return judgement with { Family = Runtime, Runtime = true };
                }

                return judgement with { Family = await Classify(draft, verdict, input.Rows!, pushed.Rows!, pushed.Sent) };
            }

            const string Runtime = "the CLR runtime's own order";

            /// <summary>Whether a failure is of the order alone, the answer holding rows of its input in the right number.</summary>
            internal static bool IsOrderOnly(OrderAllowability.Verdict verdict) =>
                verdict.Failure!.StartsWith("(A2)", StringComparison.Ordinal) || verdict.Failure.StartsWith("(A3)", StringComparison.Ordinal);

            /// <summary>
            /// The family of an answer out of its own order, by the key values it holds out of order:
            /// text from both sides of U+D800, or an integer the container holds written in [2^63, 2^64), as
            /// written or as the service prints it projected (<see cref="Printings"/>).
            /// </summary>
            static string OwnFamily(IReadOnlyDictionary<decimal, double> printings, OrderAllowability.Verdict own, IReadOnlyList<CalciteSortKey> shown)
            {
                if (own.Inversion is not (var before, var after))
                    return "out of its own order";

                var values = shown.SelectMany(k => new[] { before[k.Field], after[k.Field] }).ToList();
                if (HasBothBands(values))
                    return "text across U+D800";

                return values.Any(v => PrintedTwoWays(printings, v) is not null) ? "a double read back as another integer" : "out of its own order";
            }

            /// <summary>
            /// The double a value stands for where it is one of a container's integers printed two ways, as written
            /// or as the service prints it projected (<see cref="Printings"/>), with no white space or sign about it,
            /// which neither printing has; <c>null</c> for any other value.
            /// </summary>
            static double? PrintedTwoWays(IReadOnlyDictionary<decimal, double> printings, object? value) => value is not null
                && decimal.TryParse(value is string s ? s : CalciteOrder.Canonical(value).Split(':')[^1], NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var n)
                && printings.TryGetValue(n, out var stands) ? stands : null;

            static OrderAllowability.Verdict Verdict(OrderDraft draft, List<object?[]> input, List<object?[]> answer) => draft.Form switch
            {
                OrderForm.Min or OrderForm.Max => answer.Count == 1
                    ? OrderAllowability.JudgeExtreme(input.Select(r => r[0]).ToList(), answer[0][0], draft.Form == OrderForm.Max)
                    : new OrderAllowability.Verdict(true, $"an aggregate answered {answer.Count} rows"),
                _ => OrderAllowability.Judge(input, answer, draft.Width, draft.Collation, draft.Offset, draft.Fetch, draft.Form is not (OrderForm.Inner or OrderForm.Rows)),
            };

            /// <summary>
            /// Names a failure's family from what its witness holds.
            /// </summary>
            /// <remarks>
            /// <para>
            /// <b>Rows a comparison lost or gained</b> — an answer missing rows of its input, or holding
            /// rows it does not — are classified by what the rows that differ hold: a pushed string
            /// function, which counts code points where Calcite counts UTF-16 units; text from both
            /// sides of U+D800, in the rows, their documents or a parameter; or an integer written in
            /// [2^63, 2^64), which the emulator prints as its double in a projection where the document it
            /// returns whole keeps what was written — which is not an order's doing, and is named apart.
            /// That one is named only where it is the whole of the difference: read as the double each
            /// printing stands for, the rows must agree. It used to be named wherever a row that differed held
            /// any number past 2^53, which would have hidden a real difference over one, or beside one.
            /// </para>
            /// <para>
            /// <b>An order is asked again under another comparator.</b> An answer that would be
            /// allowable had Calcite compared text by code point, as a partition does, is the string
            /// order's. Otherwise the keys say: a key before the last whose path one document leaves
            /// absent and another holds null, which Calcite ties and the service does not; a path
            /// holding an integer the service prints projected otherwise than it holds it
            /// (<see cref="Printings"/>); a null where Calcite does not put it. A window that holds the
            /// wrong rows for none of those reasons is classified by the same statement unpaged, where a
            /// filter beneath the page lost them.
            /// </para>
            /// <para>
            /// <b>A page is a finding of its own only by its unpaged statement.</b> Where the same statement
            /// unpaged is one, a page is too if it holds rows of that statement's answer, as many as its window
            /// holds: which of them, and in what order, is then the runtime's, as for any page in process. A page
            /// holding another row, or another number of them, is not, whatever the rows that differ hold.
            /// </para>
            /// </remarks>
            async Task<string> Classify(OrderDraft draft, OrderAllowability.Verdict verdict, List<object?[]> input, List<object?[]> answer, IReadOnlyList<string> sent)
            {
                var unpaged = draft.Offset == 0 && draft.Fetch is null;

                // The finding of its own the same statement unpaged is, where the page holds rows of its answer, as
                // many as its window holds; otherwise null.
                async Task<string?> FindingUnpaged() =>
                    unpaged == false && draft.Form != OrderForm.Inner
                    && await Judge(draft with { Offset = 0, Fetch = null }) is { Finding: true, Family: string family, Answer: { } whole }
                    && OrderAllowability.Judge(whole, answer, draft.Width, [], draft.Offset, draft.Fetch, ordered: false) is { Judged: true, Failed: false } ? family : null;

                if (draft.Form == OrderForm.Rows || IsOrderOnly(verdict) == false && (unpaged || verdict.Failure!.StartsWith("(A0)", StringComparison.Ordinal)))
                {
                    var differing = Differing(draft, input, answer, lost: unpaged);

                    // Not an order: an integer written in [2^63, 2^64), which the emulator prints projected as its
                    // double, as Printings asked it, where a document read whole keeps it as written. Only where
                    // that parts the rows and nothing else does: read as the double each printing stands for, the
                    // rows agree. A difference anywhere else in them, or over any other number, is not this; nor is
                    // a page, whose missing rows are not counted here, but where its unpaged statement is this.
                    if (differing.Count > 0 && Differing(draft, input, answer, lost: unpaged, await Printings(draft.Container)).Count == 0
                        && (unpaged || await FindingUnpaged() == "a double printed two ways"))
                        return "a double printed two ways";

                    // What the filter compared, in the rows that differ, and what a parameter was bound
                    // to; or, for a parameter's comparison, every string the container holds.
                    var compared = Compared(draft);
                    var documents = draft.Identified ? differing.Select(r => Stored(draft.Container, r)).ToList() : [];
                    var values = differing.SelectMany(r => r.Take(draft.Width))
                        .Concat(documents.SelectMany(d => Strings(d, compared)))
                        .Concat(draft.Parameters)
                        .ToList();

                    // INDEX_OF's count, the emulator's alone: only on a service that counts code points, and only where
                    // a character beyond U+FFFF is among what differs — or, where the statement shows no document, among
                    // what the container holds. On Azure, or over rows that hold none, a difference is a failure; and a
                    // page is this only where its unpaged statement is.
                    if (sent.Any(s => CodePointFunctions.IsMatch(s)) && await IndexOfCountsCodePoints
                        && (HasSupplementary(values) || draft.Identified == false && HasSupplementary(draft.Container.Strings))
                        && (unpaged || await FindingUnpaged() == "INDEX_OF counts code points on the emulator"))
                        return "INDEX_OF counts code points on the emulator";

                    if (HasBothBands(values) || draft.Parameters.OfType<string>().Any() && HasBothBands(draft.Parameters.Concat(draft.Container.Strings)))
                        return "text across U+D800";

                    return "rows";
                }

                if (draft.Form is OrderForm.Min or OrderForm.Max)
                    return HasBothBands(input.Select(r => r[0])) ? "text across U+D800" : "other";

                if (OrderAllowability.Judge(input, answer, draft.Width, draft.Collation, draft.Offset, draft.Fetch, draft.Form != OrderForm.Inner, ServiceOrderModel.CompareCodePoints).Failed == false)
                    return "text across U+D800";

                if (draft.Identified)
                {
                    var documents = input.Select(r => Stored(draft.Container, r)).ToList();
                    for (var i = 0; i + 1 < draft.Terms.Count; i++)
                        if (draft.Terms[i].Expression.Path is string path
                            && documents.Any(d => KindAt(d, path) == JsonValueKind.Undefined) && documents.Any(d => KindAt(d, path) == JsonValueKind.Null))
                            return "undefined and null on a leading key";

                    var printings = await Printings(draft.Container);
                    if (draft.Terms.Any(t => t.Expression.Path is string path && documents.Any(d => d.TryGetValue(path, out var v) && v.Kind == JsonValueKind.Number && PrintedTwoWays(printings, v.Text) is not null)))
                        return "a double read back as another integer";
                }

                if (verdict.Inversion is (var before, var after) && draft.Collation.Any(k => before[k.Field] is null != after[k.Field] is null))
                    return "null placement";

                if (unpaged == false && draft.Form != OrderForm.Inner && await Judge(draft with { Offset = 0, Fetch = null }) is { Failed: true, Family: string family }
                    && (Findings.Contains(family) == false || await FindingUnpaged() == family))
                    return family;

                // An order the service computed over text from both sides of the line, which the plan
                // carried on in process: a merge union reading a pushed sort, a page above it.
                if (sent.Any(s => s.Contains(" ORDER BY ", StringComparison.Ordinal)) && HasBothBands(input.SelectMany(r => draft.Collation.Select(k => r[k.Field]))))
                    return "text across U+D800";

                return "other";
            }

            /// <summary>
            /// The rows an answer holds more often than its input does, and, where the answer should be
            /// all of its input, the rows of the input it holds less often: by what the answer selects.
            /// </summary>
            /// <param name="draft">The statement.</param>
            /// <param name="input">Its input's rows.</param>
            /// <param name="answer">Its answer's rows.</param>
            /// <param name="lost">Whether rows the answer lacks count.</param>
            /// <param name="printed">
            /// A container's integers printed two ways (<see cref="Printings"/>), read as the double each printing
            /// stands for, so that only what else parts the rows is left; <c>null</c> to read every value as it is.
            /// </param>
            static List<object?[]> Differing(OrderDraft draft, List<object?[]> input, List<object?[]> answer, bool lost, IReadOnlyDictionary<decimal, double>? printed = null)
            {
                string Value(object? value) => printed is not null && PrintedTwoWays(printed, value) is double stands
                    ? "printed two ways:" + stands.ToString("R", CultureInfo.InvariantCulture)
                    : CalciteOrder.Canonical(value);

                string Row(object?[] row) => string.Join(" | ", row.Take(draft.Width).Select(Value));

                var held = input.GroupBy(Row).ToDictionary(g => g.Key, g => g.ToList());
                var differing = new List<object?[]>();

                foreach (var row in answer)
                {
                    if (held.TryGetValue(Row(row), out var same) && same.Count > 0)
                        same.RemoveAt(same.Count - 1);
                    else
                        differing.Add(row);
                }

                if (lost)
                    differing.AddRange(held.Values.SelectMany(rows => rows));

                return differing;
            }

            static JsonValueKind KindAt(Dictionary<string, (JsonValueKind Kind, string Text)> stored, string path) =>
                stored.TryGetValue(path, out var value) ? value.Kind : JsonValueKind.Undefined;

            /// <summary>The stored values of a row's document, by top-level property, absent ones absent.</summary>
            static Dictionary<string, (JsonValueKind Kind, string Text)> Stored(OrderContainer container, object?[] row)
            {
                if (row[0] is not string id || row[1] is not string partition || container.ById.TryGetValue((partition, id), out var document) == false)
                    return [];

                return document.EnumerateObject().ToDictionary(p => p.Name, p => (p.Value.ValueKind, p.Value.GetRawText()));
            }

            /// <summary>The strings a row's document holds at the given paths, for the characters a comparison may part over.</summary>
            static IEnumerable<object?> Strings(Dictionary<string, (JsonValueKind Kind, string Text)> stored, IReadOnlySet<string> paths) =>
                stored.Where(p => paths.Contains(p.Key) && p.Value.Kind == JsonValueKind.String).Select(p => (object?)JsonSerializer.Deserialize<string>(p.Value.Text));

            /// <summary>The top-level paths a statement's filters read: its accessors and <c>id</c>.</summary>
            static IReadOnlySet<string> Compared(OrderDraft draft)
            {
                var sql = string.Join(" ", draft.Where.Concat(draft.Other).Select(w => w.Sql));
                var paths = Accessor.Matches(sql).Select(m => m.Groups["path"].Value).ToHashSet(StringComparer.Ordinal);
                if (sql.Contains("c.\"id\"", StringComparison.Ordinal))
                    paths.Add("id");

                return paths;
            }

            /// <summary>The bands a string's units fall in: 1 below U+D800, 2 from U+E000, 4 a surrogate.</summary>
            static int Bands(string s) => s.Aggregate(0, (b, c) => b | (char.IsSurrogate(c) ? 4 : c >= '\uE000' ? 2 : 1));

            static bool HasBothBands(IEnumerable<object?> values) => (values.OfType<string>().Aggregate(0, (b, s) => b | Bands(s)) & 6) == 6;

            /// <summary>Whether any of the values is a string holding a character beyond U+FFFF, a surrogate pair.</summary>
            static bool HasSupplementary(IEnumerable<object?> values) => values.OfType<string>().Any(s => (Bands(s) & 4) != 0);

            /// <summary>
            /// The smallest part of a failing statement that fails too, adapter failures only: the first
            /// smaller statement that does, and is no finding of its own, narrowed in its turn.
            /// </summary>
            public async Task<OrderJudgement> Narrow(OrderJudgement failing)
            {
                foreach (var smaller in failing.Draft.Smaller())
                    if (await Judge(smaller) is { Failed: true, Finding: false } failed)
                        return await Narrow(failed);

                return failing;
            }

            /// <summary>
            /// Judges an item: one statement, or a keyset's three pages, each bound from the last row the
            /// page before it answered, and each judged on its own.
            /// </summary>
            public async Task<IReadOnlyList<OrderJudgement>> JudgeItem(OrderDraft draft)
            {
                var first = await Judge(draft);
                if (draft.Keyset == false)
                    return [first];

                var pages = new List<OrderJudgement> { first };
                var term = draft.Terms[0];

                while (pages.Count < 3 && pages[^1].Answer is { Count: > 0 } answer && answer[^1][2] is string last)
                {
                    var next = draft with { Where = [new OrderConjunct($"{term.Expression.Sql} {(term.Descending ? "<" : ">")} ?", true, last)] };
                    pages.Add(await Judge(next));
                }

                return pages;
            }

        }

        /// <summary>
        /// Every generated statement whose answer depends on an order answers one that Calcite's
        /// semantics allow, sends only what Azure accepts, and does not fail where Calcite answers.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A default run of the class since the anchored read.</b> Before the order the service computes
        /// was asked in one place, the adapter pushed orders it could not prove and failed in four families:
        /// text either side of U+D800, over <c>id</c>, a declared string and their keysets and extremes;
        /// the two nulls of a leading key in a multi-key sort; 2^63 stored as a double; and
        /// <c>_etag</c>, which Azure refuses to order by. Asked once, no order it pushes fails; with the
        /// reader completing what the rows can prove, those of the first and third families that the plan
        /// declined push again, checked as they arrive, and none fails either. What still answers wrongly
        /// is two families that are not orders, <see cref="Findings"/>, reported apart where the statement
        /// sent no order. See <c>DESIGN.md</c> under <em>Differential testing</em> for the counts.
        /// </para>
        /// <para>
        /// <c>COSMOS_ORDER_GATE=1</c> asks for the gate's <see cref="GateOrderedItems"/>, of which the
        /// default <see cref="DefaultOrderedItems"/> are the first. <c>COSMOS_MEASUREMENT_LOG</c> names a
        /// file every failure is written to in full.
        /// </para>
        /// <para>
        /// <b>A floor per pushed kind is the gate's other half.</b> "As many as possible" is a number
        /// the gate holds: a stage that pushes orders records how many of the default run's statements
        /// push each kind in <see cref="PushedFloors"/>, and pushing fewer fails. The floors are the
        /// static question's: what it proves at plan time, before any proof completed as the rows arrive.
        /// <c>orders_ascii</c> has floors of its own, its declared characters being what its strings'
        /// orders are proved by: a pattern read that proved less would show there first.
        /// </para>
        /// </remarks>
        /// <summary>
        /// The keyset seek past two keys chapter 9.5 recommends, <c>s &gt; ? OR (s = ? AND id &gt; ?)</c> ordered by both
        /// and paged, over a container whose <c>s</c> and <c>id</c> hold strings either side of U+D800 and declare no
        /// characters: pushed whole, its comparisons under the <c>OR</c> weakened where a value is no anchor and the
        /// conjunct rechecked as the rows arrive, and every page one Calcite allows.
        /// </summary>
        /// <remarks>
        /// The values are the strings the documents hold, so that each page starts where a reader paging the container
        /// would start it — an anchor, a string past U+D800, the empty string — and the page sizes leave edges inside and
        /// outside a run of strings the two orders part. The plant stays in the containers, so that under the emulator a
        /// row holding U+0000 that a comparison sent exact would keep or drop wrongly is there to be seen.
        /// </remarks>
        [Fact]
        public async Task ASeekPastTwoKeysIsOneCalciteAllows()
        {
            if (_container is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var containers = await OrderContainersSeeded();

            const string S = "JSON_VALUE(c.\"DOC\", '$.s')";
            const string Where = $"FROM orders_declared AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)";
            CalciteSortKey[] keys = [new(0, false, false), new(1, false, false)];

            var failures = new List<string>();
            var runtime = new List<string>();
            var pushed = 0;

            foreach (var s in new[] { "", "a", "a\U0001F600", "\uE000", "\U0001F600", "\uFFFF" })
                foreach (var id in new[] { "a", "a\U0001F600", "\uFF21" })
                    foreach (var fetch in new[] { 2, 5 })
                    {
                        var sql = $"SELECT {S} AS \"s\", c.\"id\" AS \"id\" {Where} ORDER BY 1, 2";
                        object?[] parameters = [s, s, id];
                        var sent = new List<string>();

                        var answer = (await Run($"{sql} FETCH NEXT {fetch} ROWS ONLY", true, sent, containers, parameters)).Select(r => r as object?[] ?? [r]).ToList();
                        var input = (await Run($"SELECT {S} AS \"s\", c.\"id\" AS \"id\" {Where}", false, null, containers, parameters)).Select(r => r as object?[] ?? [r]).ToList();
                        var ordered = sent.Any(q => q.Contains(" ORDER BY ", StringComparison.Ordinal));

                        var verdict = OrderAllowability.Judge(input, answer, 2, keys, 0, fetch, ordered: true);
                        var shown = $"{sql} FETCH NEXT {fetch} ROWS ONLY [{string.Join(", ", parameters.Select(OrderAllowability.Show))}]\n  {verdict.Failure}\n  sent: {string.Join(" || ", sent)}";

                        // The seek unpaged holds the right rows, in an order the runtime gave where the service was handed none.
                        async Task<bool> UnpagedIsRuntimes()
                        {
                            var unsent = new List<string>();
                            var unpaged = OrderAllowability.Judge(input, (await Run(sql, true, unsent, containers, parameters)).Select(r => r as object?[] ?? [r]).ToList(), 2, keys, 0, null, ordered: true);
                            return unpaged.Failed == false || unsent.Any(q => q.Contains(" ORDER BY ", StringComparison.Ordinal)) == false && OrderJudge.IsOrderOnly(unpaged);
                        }

                        // As the yardstick judges: where the service was handed no order and the answer holds the right rows,
                        // the order is the CLR runtime's, multi-key text by culture; a window of the wrong rows only where the
                        // same seek unpaged holds the right ones.
                        if (verdict.Failed && ordered == false && OrderJudge.IsOrderOnly(verdict)
                            && (verdict.Failure!.StartsWith("(A3)", StringComparison.Ordinal) == false || await UnpagedIsRuntimes()))
                            runtime.Add(shown);
                        else if (verdict.Failed)
                            failures.Add(shown);

                        if (ordered && sent.Any(q => q.Contains(" OR ", StringComparison.Ordinal)))
                            pushed++;
                    }

            if (runtime.Count > 0)
                Log($"## ASeekPastTwoKeysIsOneCalciteAllows: {runtime.Count} pages the CLR runtime's own order\n" + string.Join("\n", runtime));

            failures.Should().BeEmpty("every page of the seek must be one Calcite allows:\n" + string.Join("\n", failures));

            // Under the emulator s and id may hold U+0000, which it orders as it stores it: the sort and the comparisons
            // over them are refused there, and the seek runs in process (reports/emu-nul/spec.md, D4, D6).
            pushed.Should().Be(CosmosEmulator.ServiceTarget == CosmosServiceTarget.Emulator ? SeekPushedUnderTheEmulator : 36, "the seek is pushed whole, ordered and filtered, whatever its values hold, where the target orders them as Calcite");
        }

        /// <summary>
        /// How many of the seek's 36 statements push under the emulator, read there on 8085: none, its sort and its
        /// comparisons being over <c>s</c> and <c>id</c>, which declare no characters and so may hold U+0000.
        /// </summary>
        const int SeekPushedUnderTheEmulator = 0;

        [Fact]
        public async Task EveryOrderIsOneCalciteAllows()
        {
            if (_container is null)
                Assert.Skip("Differential testing needs a service. " + (_initializationFailure ?? "No account is reachable at " + Endpoint));

            var containers = await OrderContainersSeeded();

            var generator = new OrderGenerator(new Random(OrderSeed));
            var items = Enumerable.Range(0, OrderedItems).Select(i => generator.Next(OrderContainers[i % OrderContainers.Length])).ToList();

            var judge = new OrderJudge(containers);

            // How the service prints each integer that reads back two ways, asked before anything is judged, so that a
            // printing the yardstick cannot read fails it whatever the statements meet.
            foreach (var container in OrderContainers)
                await judge.Printings(container);

            var judged = new IReadOnlyList<OrderJudgement>[items.Count];
            var clock = Stopwatch.StartNew();

            var done = 0;
            await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions { MaxDegreeOfParallelism = PartitionParallelism }, async (i, _) =>
            {
                judged[i] = await judge.JudgeItem(items[i]);

                if (Interlocked.Increment(ref done) % 50 == 0)
                    Log($"orders: judged {done} of {items.Count} in {clock.Elapsed.TotalSeconds:F0} s");
            });

            // The planted pass: the forms that compare text, over the planted values beside the generated ones. Judged as
            // any other statement, and counted toward no floor.
            var plantedItems = OrderContainers.SelectMany(OrderGenerator.Planted).ToList();
            var plantedJudged = new IReadOnlyList<OrderJudgement>[plantedItems.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, plantedItems.Count), new ParallelOptions { MaxDegreeOfParallelism = PartitionParallelism }, async (i, _) =>
            {
                plantedJudged[i] = await judge.JudgeItem(plantedItems[i]);
            });

            var judging = clock.Elapsed;
            var all = judged.SelectMany(j => j).ToList();
            var planted = plantedJudged.SelectMany(j => j).ToList();
            // A wrong answer in a family that is no order's, already a finding of its own: reported, not held against the
            // orders. See Findings.
            var findings = all.Concat(planted).Where(j => j.Finding).ToList();
            var failing = all.Concat(planted).Where(j => j.Failed && findings.Contains(j) == false).ToList();
            var narrowed = new OrderJudgement[failing.Count];

            await Parallel.ForEachAsync(Enumerable.Range(0, failing.Count), new ParallelOptions { MaxDegreeOfParallelism = PartitionParallelism }, async (i, _) =>
            {
                narrowed[i] = await judge.Narrow(failing[i]);
            });

            var pushedKinds = all.Where(j => j.Judged).GroupBy(PushedKind).ToDictionary(g => g.Key, g => g.Count());
            var pushedByContainer = all.Where(j => j.Judged).GroupBy(j => (j.Draft.Container.Name, PushedKind(j))).ToDictionary(g => g.Key, g => g.Count());
            int Pushed((string? Container, string Kind) floor) => floor.Container is string container
                ? pushedByContainer.GetValueOrDefault((container, floor.Kind))
                : pushedKinds.GetValueOrDefault(floor.Kind);
            var families = failing.GroupBy(f => f.Family ?? "other").OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
            var runtime = all.Concat(planted).Where(j => j.Runtime).ToList();

            var size = items.Count == GateOrderedItems ? "the gate's" : "the first of the gate's " + GateOrderedItems + "; COSMOS_ORDER_GATE=1 asks for all of them";
            var summary = $"{items.Count} items ({size}), {all.Count} statements, {all.Count(j => j.Judged == false)} not judged, " +
                $"pushed {string.Join(", ", pushedKinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value}"))}; " +
                $"the planted pass {planted.Count} statements, {planted.Count(j => j.Judged == false)} not judged, {planted.Count(j => j.Pushed)} pushing an order; " +
                $"{failing.Count} failing ({string.Join(", ", families)}); {runtime.Count} the CLR runtime's own; " +
                $"{findings.Count} findings of their own ({string.Join(", ", findings.GroupBy(f => f.Family).Select(g => $"{g.Key} {g.Count()}"))}); " +
                $"{judge.Statements} runs; judged in {judging.TotalSeconds:F1} s, narrowed in {(clock.Elapsed - judging).TotalSeconds:F1} s";

            // One entry per smallest witness, most statements first.
            var witnesses = Enumerable.Range(0, failing.Count)
                .GroupBy(i => narrowed[i].Draft.ToString())
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"[{narrowed[g.First()].Family}] {g.Key}\n  the smallest failing part of {g.Count()} statement(s), among them {failing[g.First()].Draft}\n  " +
                    narrowed[g.First()].Failure + "\n  sent: " + string.Join(" || ", narrowed[g.First()].Sent))
                .ToList();

            Log("## EveryOrderIsOneCalciteAllows: " + summary);
            Trace(all.Concat(planted));
            foreach (var witness in witnesses)
                Log("### " + witness);
            foreach (var own in runtime)
                Log($"### the CLR runtime's own: {own.Draft}\n  {own.Failure}");
            foreach (var finding in findings)
                Log($"### a finding of its own, [{finding.Family}]: {finding.Draft}\n  {finding.Failure}\n  sent: {string.Join(" || ", finding.Sent)}");

            var floors = PushedFloors.Where(f => f.Target == CosmosEmulator.ServiceTarget && Pushed((f.Container, f.Kind)) < (items.Count == GateOrderedItems ? f.Gate : f.Default))
                .Select(f => $"{(f.Container is null ? "" : f.Container + " ")}{f.Kind}: {Pushed((f.Container, f.Kind))} pushed, the floor is {(items.Count == GateOrderedItems ? f.Gate : f.Default)}")
                .ToList();

            witnesses.Concat(floors).Should().BeEmpty($"every order the service computes must be one Calcite allows, and as many must push as did ({summary}; {witnesses.Count} distinct smallest witnesses)");
        }

        /// <summary>
        /// Writes every statement's judgement, one line each, to the file <c>COSMOS_ORDER_TRACE</c>
        /// names, where it names one: what was pushed and what came of it, for comparing two commits.
        /// </summary>
        static void Trace(IEnumerable<OrderJudgement> judgements)
        {
            var trace = Environment.GetEnvironmentVariable("COSMOS_ORDER_TRACE");
            if (string.IsNullOrEmpty(trace))
                return;

            static string Cell(string? text) => (text ?? "").Replace('\t', ' ').Replace('\n', ' ');

            System.IO.File.WriteAllLines(trace, judgements.Select(j => string.Join('\t',
                j.Draft.Container.Name, j.Draft.Form, PushedKind(j), j.Judged ? (j.Failed ? "failed" : j.Runtime ? "runtime" : "allowable") : "not judged",
                Cell(j.Family), Cell(j.Failure), Cell(j.Draft.ToString()), Cell(string.Join(" || ", j.Sent)))));
        }

        /// <summary>
        /// The families of wrong answer that are no order's, each a finding of its own that <c>TODO.md</c>
        /// records, and held apart where the statement sent the service no order, both the emulator's alone:
        /// <c>INDEX_OF</c>, which it counts by code point where Azure and Calcite count UTF-16 units (section 4,
        /// <em>A string function pushes only where its characters are proved</em>) — named only on a service
        /// measured to count so, and where the rows that differ hold a character it counts otherwise — and an integer written in
        /// [2^63, 2^64), which it prints one way in a projection and another in a document read whole (section 7). Each leaves a statement
        /// that orders nothing at the service answering another value, which the yardstick meets because
        /// its keys are drawn from every reading; one that sent an order is judged as any other, and a page
        /// is one only where its unpaged statement is.
        /// </summary>
        static readonly HashSet<string> Findings = new(StringComparer.Ordinal)
        {
            "INDEX_OF counts code points on the emulator",
            "a double printed two ways",
        };

        /// <summary>
        /// What a statement had the service compute, for the floors: a sort, an extreme, a page with no
        /// order, or nothing.
        /// </summary>
        static string PushedKind(OrderJudgement judgement) =>
            judgement.Sent.Any(s => s.Contains(" ORDER BY ", StringComparison.Ordinal)) ? "sort"
            : judgement.Sent.Any(s => ExtremeSent.IsMatch(s)) ? "extreme"
            : judgement.Sent.Any(s => s.Contains(" OFFSET ", StringComparison.Ordinal)) ? "page"
            : judgement.Sent.Any(s => s.Contains("\"$c0\":", StringComparison.Ordinal)) ? "comparison"
            : "in process";

        /// <summary>
        /// The least number of the yardstick's statements each kind must push, over the default run and
        /// over the gate, in every container or in one: as many as pushed when the floors were last raised,
        /// measured on the emulator. Each stage that changes what pushes records its counts here.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The declared characters of <c>orders_ascii</c>, read from its patterns, raised its judged sorts
        /// from 38 to 84 of the gate's and its extremes from 7 to 13, and the other two containers by none.
        /// </para>
        /// <para>
        /// The anchored read raised the gate's judged sorts from 110 to 217 and its extremes from 20 to 25,
        /// and pushes 26 comparisons with a parameter the reader rechecks; the default run's sorts from 17 to
        /// 31 and its extremes from 4 to 5. The gain is in the containers that declare no characters: sorts
        /// over <c>id</c> and over text of any character, their pages and keysets, <c>RETURNING BIGINT</c>
        /// over an integer nothing bounds, <c>MAX(id)</c> — <c>orders_plain</c> from 12 sorts to 27 and
        /// <c>orders_declared</c> from 14 to 99 — and <c>orders_ascii</c> gains its unbounded integers, 84
        /// to 91. Each container's floors are its own, so that losing what the rows complete shows where it
        /// was lost.
        /// </para>
        /// <para>
        /// The string functions' rule took one of those 91 (<c>CosmosStringFunctions</c>): a sort beneath
        /// <c>UPPER(e) &lt;&gt; 'a'</c>, <c>e</c> an <c>enum</c> holding é and U+4E00, whose case mapping stays in
        /// process, ASCII being where Java's mapping and the service's are known to agree. With it the code-point
        /// family's three findings went: <c>CHAR_LENGTH</c> no longer pushes over text of any character.
        /// </para>
        /// <para>
        /// <c>LIKE</c> over a path declared a string, pushed exactly where it was refused as a rendering, raised the
        /// gate's sorts from 219 to 225 — <c>orders_declared</c> 102 to 107, <c>orders_ascii</c> 90 to 91 — and its pages
        /// from 2 to 3, and the default run's sorts to 35: a sort beneath <c>t LIKE 'a%'</c> was Calcite's, with the
        /// filter, and is the service's with <c>STARTSWITH(c.t, @p0)</c> beside it. One
        /// comparison with a parameter went to the sorts, which a statement counts first: <c>id &lt; ?</c> beside
        /// <c>t LIKE 'a%'</c>, its sort now pushed too, so the gate's comparisons are 25, <c>orders_declared</c>'s 21.
        /// </para>
        /// <para>
        /// The switch to the rendering graph lowered seven of the gate's, measured on the emulator, under its set: a text
        /// ordering over a string nothing keeps U+0000 out of — <c>s</c> and <c>t</c> in <c>orders_ascii</c>, whose pattern
        /// admits U+0000, <c>s</c>, <c>t</c> and the undeclared <c>id</c> in <c>orders_declared</c>, <c>id</c> in
        /// <c>orders_plain</c> — which the emulator orders as stored, is declined (O2's residue, R4), and the sort or extreme
        /// above it stays in process with it. Sorts went from 225 to 220, <c>orders_declared</c> 107 to 103 and
        /// <c>orders_ascii</c> 91 to 90; extremes from 25 to 23, <c>orders_ascii</c> 13 to 12 and <c>orders_plain</c> 4 to 3.
        /// The translator's pushes there were unproven on the emulator, so each loss is a correctness fix (owner, 2026-10-22),
        /// its statement listed in <c>TODO.md</c>; under Azure's set they push. The default run's floors held.
        /// </para>
        /// <para>
        /// The floors are per target from the fix for the emulator's U+0000 on, the Azure rows those above, unchanged. Under
        /// the emulator's set a text sort, <c>MIN</c> and <c>MAX</c> over text that may hold U+0000 are refused either way,
        /// and so is an ordering of such text against a parameter, a literal or another path (D4 to D7 of
        /// <c>reports/emu-nul/spec.md</c>): read on 8085, the default run's sorts went from 35 to 17, its extremes from 5 to
        /// 3; the gate's sorts from 220 to 106, extremes from 23 to 18, comparisons from 25 to 17, its pages held. An
        /// ordering against a parameter is then refused whatever the path holds, the anchor on a value holding no U+0000
        /// cut (owner, 2026-11-01, "Cut it"): the default run's comparisons went from 6 to none, its sorts from 17 to 15;
        /// the gate's comparisons from 17 to none, its sorts from 106 to 77, each beneath such an ordering. Every loss is
        /// one of those kinds, a correctness fix on the emulator (owner, 2026-10-31, "Yes, fix PR first") or a push the cut
        /// refuses, listed in <c>TODO.md</c>; under Azure's set every one pushes.
        /// </para>
        /// </remarks>
        static readonly (CosmosServiceTarget Target, string? Container, string Kind, int Default, int Gate)[] PushedFloors =
        [
            (CosmosServiceTarget.Azure, null, "sort", 35, 220),
            (CosmosServiceTarget.Azure, null, "extreme", 5, 23),
            (CosmosServiceTarget.Azure, null, "page", 0, 3),
            (CosmosServiceTarget.Azure, null, "comparison", 5, 25),
            (CosmosServiceTarget.Azure, "orders_plain", "sort", 5, 27),
            (CosmosServiceTarget.Azure, "orders_plain", "extreme", 0, 3),
            (CosmosServiceTarget.Azure, "orders_declared", "sort", 19, 103),
            (CosmosServiceTarget.Azure, "orders_declared", "extreme", 3, 8),
            (CosmosServiceTarget.Azure, "orders_declared", "comparison", 3, 21),
            (CosmosServiceTarget.Azure, "orders_ascii", "sort", 11, 90),
            (CosmosServiceTarget.Azure, "orders_ascii", "extreme", 2, 12),

            (CosmosServiceTarget.Emulator, null, "sort", 15, 77),
            (CosmosServiceTarget.Emulator, null, "extreme", 3, 18),
            (CosmosServiceTarget.Emulator, null, "page", 0, 3),
            (CosmosServiceTarget.Emulator, null, "comparison", 0, 0),
            (CosmosServiceTarget.Emulator, "orders_plain", "sort", 4, 12),
            (CosmosServiceTarget.Emulator, "orders_plain", "extreme", 0, 2),
            (CosmosServiceTarget.Emulator, "orders_declared", "sort", 5, 26),
            (CosmosServiceTarget.Emulator, "orders_declared", "extreme", 2, 6),
            (CosmosServiceTarget.Emulator, "orders_declared", "comparison", 0, 0),
            (CosmosServiceTarget.Emulator, "orders_ascii", "sort", 6, 39),
            (CosmosServiceTarget.Emulator, "orders_ascii", "extreme", 1, 10),
        ];

    }

}
