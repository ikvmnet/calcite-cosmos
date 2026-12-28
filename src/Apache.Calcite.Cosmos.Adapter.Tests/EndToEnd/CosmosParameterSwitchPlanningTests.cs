using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd.Corpus;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Planning;

using FluentAssertions;

using org.apache.calcite.plan;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What the rendering graph's switch over a comparison with a parameter decides in a plan (3B, the spec's §10.4): the
    /// comparisons it declines as correctness fixes computed in process, each statement holding no slot of their parameter,
    /// and what a conjunct the translator keeps still writes. Planned as the differential plans, with its function
    /// libraries, so that <c>SAFE_CAST</c> plans; nothing is run.
    /// </summary>
    public class CosmosParameterSwitchPlanningTests
    {

        /// <summary>A canonical lower-case <c>UUID</c>, as the stored form spells one.</summary>
        const string Uuid = "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

        /// <summary>A container declaring <c>d</c> a calendar date spelled <c>YYYY-MM-DD</c>, and nothing else.</summary>
        static CosmosContainerMetadata Dates(CosmosServiceTarget target) => TestReasoning.Bind(new CosmosContainerMetadata("dates", ["/category"]))
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                """{ "type": "object", "properties": { "d": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" } } }""")!))
            .WithServiceTarget(target);

        /// <summary>
        /// A container declaring <c>d</c> a calendar date, <c>ref</c> a canonical <c>UUID</c>, <c>t</c> a string or null and its
        /// partition key <c>k</c> a short lower-case word: a <c>UUID</c> cast compared with a parameter keeps its conjunct on
        /// the translator, whose stored writers spell <c>d</c> and <c>ref</c>, and whose ordering of the key is proven by the
        /// key's characters.
        /// </summary>
        static CosmosContainerMetadata Kept(CosmosServiceTarget target) => TestReasoning.Bind(new CosmosContainerMetadata("kept", ["/k"]))
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse($$"""
                { "type": "object", "properties": {
                    "d": { "type": "string", "pattern": "^[0-9]{4}-[0-9]{2}-[0-9]{2}$" },
                    "ref": { "type": "string", "pattern": "{{Uuid}}" },
                    "t": { "type": ["string", "null"] },
                    "k": { "type": "string", "pattern": "^[a-z]{1,8}$" } } }
                """)!))
            .WithServiceTarget(target);

        /// <summary>
        /// A container declaring <c>s</c> a string of every document, <c>t</c> a string or null, <c>n</c> a small integer,
        /// <c>b</c> a boolean, <c>flag</c> the text <c>true</c> or the boolean, and <c>label</c> a string and <c>ref</c> a
        /// canonical <c>UUID</c> of the kind <c>x</c> and of the number 2: what a comparison with a parameter licenses
        /// beside it is asked over it.
        /// </summary>
        static CosmosContainerMetadata Kinds(CosmosServiceTarget target) => TestReasoning.Bind(new CosmosContainerMetadata("kinds", ["/k"]))
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse($$"""
                { "type": "object", "required": ["s"], "properties": {
                    "s": { "type": "string" },
                    "t": { "type": ["string", "null"] },
                    "n": { "type": "integer", "minimum": -100, "maximum": 100 },
                    "b": { "type": "boolean" },
                    "flag": { "enum": ["true", true] },
                    "kind": { "type": "string" },
                    "num": { "type": "integer" } },
                  "allOf": [
                    { "if": { "required": ["kind"], "properties": { "kind": { "const": "x" } } },
                      "then": { "required": ["label"], "properties": { "label": { "type": "string" }, "ref": { "type": "string", "pattern": "{{Uuid}}" } } } },
                    { "if": { "required": ["num"], "properties": { "num": { "const": 2 } } },
                      "then": { "required": ["label"], "properties": { "label": { "type": "string" }, "ref": { "type": "string", "pattern": "{{Uuid}}" } } } } ] }
                """)!))
            .WithServiceTarget(target);

        /// <summary>
        /// A container declaring, of every document that holds a <c>label</c>, the kind <c>x</c> and <c>ref</c> a canonical
        /// <c>UUID</c>: a branch its path's presence alone guards.
        /// </summary>
        static CosmosContainerMetadata Labelled(CosmosServiceTarget target) => TestReasoning.Bind(new CosmosContainerMetadata("labelled", ["/k"]))
            .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse($$"""
                { "type": "object", "properties": { "label": { "type": "string" } },
                  "if": { "required": ["label"] },
                  "then": { "required": ["kind"], "properties": { "kind": { "const": "x" }, "ref": { "type": "string", "pattern": "{{Uuid}}" } } } }
                """)!))
            .WithServiceTarget(target);

        /// <summary>A statement planned as the differential plans it, its plan's text and each Cosmos subtree's statement.</summary>
        static (string Plan, IReadOnlyList<CosmosQuery> Queries) Plan(string sql, params CosmosContainerMetadata[] containers)
        {
            var planned = RenderingInputs.Differential("switch", [sql], containers).Single().Plan();
            var queries = new List<CosmosQuery>();
            foreach (var cosmos in PlanDigests.Subtrees(planned, n => n is CosmosRel))
                if (PlannerHarness.TableOf(cosmos) is { } table)
                {
                    var implementor = new CosmosImplementor(cosmos.getCluster().getRexBuilder(), table.Container);
                    implementor.Visit(cosmos);
                    queries.Add(implementor.Build());
                }

            return (RelOptUtil.toString(planned).Trim().Replace("\r\n", "\n"), queries);
        }

        /// <summary>Whether a node outside the Cosmos convention reads a parameter: a comparison with one computed in process.</summary>
        static bool ReadsInProcess(string plan) => plan.Split('\n').Any(line => line.TrimStart().StartsWith("Cosmos", System.StringComparison.Ordinal) == false && line.Contains("?0", System.StringComparison.Ordinal));

        static IEnumerable<CosmosDynamicValue> Slots(IReadOnlyList<CosmosQuery> queries) => queries.SelectMany(q => q.Parameters).Select(p => p.Value).OfType<CosmosDynamicValue>();

        /// <summary>
        /// A declared calendar date read through a <c>DATE</c> or <c>TIMESTAMP</c> cast and compared with a parameter, bare
        /// or cast or safely cast to the cast's type, under each comparison and <c>IN</c>, is computed in process under
        /// both targets, its statement holding no slot of the parameter. The cast reads day <c>00</c> as the last day of
        /// the month before, which the stored text compares as itself, so the comparison the translator wrote in the stored
        /// spelling lost or added that document at a month's end under <c>=</c>, <c>&lt;&gt;</c>, <c>&lt;=</c>, <c>&gt;</c>
        /// and <c>IN</c>, a correctness fix; under <c>&lt;</c> and <c>&gt;=</c> the text agreed, and the decline costs
        /// request units alone, until the rendering graph reads the cast as a range.
        /// </summary>
        [Fact]
        public void ADateCastComparedWithAParameterIsComputedInProcess()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Dates(target);
                foreach (var type in new[] { "DATE", "TIMESTAMP" })
                    foreach (var parameter in new[] { "?", $"CAST(? AS {type})", $"SAFE_CAST(? AS {type})" })
                        foreach (var predicate in new[] { "=", "<>", "<", "<=", ">", ">=" }.Select(op => $"{op} {parameter}").Append($"IN ({parameter}, {parameter})"))
                        {
                            var sql = $"SELECT c.\"id\" FROM dates AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.d') AS {type}) {predicate}";
                            var (plan, queries) = Plan(sql, container);
                            ReadsInProcess(plan).Should().BeTrue($"{target}: {sql} is Calcite's: {plan}");
                            Slots(queries).Should().BeEmpty($"{target}: {sql} sends no slot of its parameter");
                        }
            }
        }

        /// <summary>
        /// The conjuncts the translator keeps since the switch, each written as it was (the spec's §8.3 item 13, wrong
        /// pushes left to 3C): a date cast compared with a parameter beside a <c>UUID</c> cast compared with one, beside a
        /// <c>SAFE_CAST</c> of the stored date, and in a <c>CASE</c> whose value is compared or tested, each in the stored
        /// spelling under both targets; and the partition key's <c>VARIANT</c> ordered against a parameter beside a
        /// <c>UUID</c> cast compared with one, sent as written under Production, whose key holds only characters below U+D800,
        /// though Calcite fails to compile the ordering. The <c>UUID</c>'s slot is written from the box Calcite's runtime
        /// holds a <c>UUID</c> in.
        /// </summary>
        [Fact]
        public void AConjunctTheTranslatorKeepsIsWrittenAsItWas()
        {
            const string D = "CAST(JSON_VALUE(c.\"DOC\", '$.d') AS DATE)", Ref = "CAST(JSON_VALUE(c.\"DOC\", '$.ref') AS UUID)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kept(target);
                foreach (var predicate in new[]
                {
                    $"{D} = ? OR {Ref} = ?", $"{D} = ? OR SAFE_CAST(JSON_VALUE(c.\"DOC\", '$.d') AS DATE) = ?",
                    $"CASE WHEN {D} = CAST(? AS DATE) THEN 1 ELSE 0 END = 1", $"CASE WHEN {D} = CAST(? AS DATE) THEN 1 END IS NOT NULL",
                })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM kept AS c WHERE {predicate}", container);
                    ReadsInProcess(plan).Should().BeFalse($"{target}: {predicate} is the service's: {plan}");
                    var query = queries.Single();
                    query.Sql.Should().Contain("(c.d = @p", $"{target}: {predicate}");
                    Slots(queries).Where(s => s.Form is not null).Select(s => s.Form).Should().Contain(CosmosTemporalForms.Iso8601Date, $"{target}: {predicate} is written in the stored spelling");
                }

                var uuid = Plan($"SELECT c.\"id\" FROM kept AS c WHERE {D} = ? OR {Ref} = ?", container).Queries.Single();
                var written = CosmosQueries.Bind(uuid, new Values(new Dictionary<string, object?>
                {
                    ["?0"] = java.lang.Integer.valueOf(19782),
                    ["?1"] = org.apache.calcite.util.UuidValue.fromString("0e984725-c51c-4bf4-9960-e1c80e27aba0"),
                })).Parameters.Select(p => p.Value).OfType<string>();
                written.Should().Contain("0e984725-c51c-4bf4-9960-e1c80e27aba0", "the UUID is written in its stored spelling from the box Calcite holds it in");
            }

            var (azurePlan, azure) = Plan($"SELECT c.\"id\" FROM kept AS c WHERE c.\"$.k\" < ? OR {Ref} = ?", Kept(CosmosServiceTarget.Azure));
            ReadsInProcess(azurePlan).Should().BeFalse(azurePlan);
            azure.Single().Sql.Should().Contain("(c.k < @p0)", "the key's ordering is written as it was, in the conjunct the translator keeps");
        }

        /// <summary>
        /// A conjunct holding a term the plan does not read, a function such as <c>FLOOR</c>, is the translator's whole under
        /// both targets, as one beside a <c>UUID</c> cast compared with a parameter is, so a
        /// comparison the rendering graph declines where the conjunct is its own is written in it as before: a
        /// <c>TINYINT</c> ordering against a parameter, which answers where Calcite fails, <c>RETURNING TINYINT</c> boxing no
        /// number, and a <c>REAL</c> comparison, which Calcite compares as floats. So is integer arithmetic the plan does not
        /// read, a negation, which the service computes in doubles where Calcite's <c>INTEGER</c> wraps.
        /// </summary>
        [Fact]
        public void AConjunctHoldingATermThePlanDoesNotReadIsWrittenWhole()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var containers = RenderingInputs.Containers.Select(c => c.WithServiceTarget(target)).ToArray();
                foreach (var (predicate, written, type) in new[]
                {
                    ("FLOOR(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)) = 0 OR JSON_VALUE(c.\"DOC\", '$.k' RETURNING TINYINT) < ?", "OR (c.k < @p", org.apache.calcite.sql.type.SqlTypeName.TINYINT),
                    ("FLOOR(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)) = 1 OR JSON_VALUE(c.\"DOC\", '$.k' RETURNING REAL) > ?", "OR (c.k > @p", org.apache.calcite.sql.type.SqlTypeName.REAL),
                    ("-JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER) > ?", "((-c.k) > @p", org.apache.calcite.sql.type.SqlTypeName.INTEGER),
                })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM ordering AS c WHERE {predicate}", containers);
                    ReadsInProcess(plan).Should().BeFalse($"{target}: {predicate} is the translator's: {plan}");
                    queries.Single().Sql.Should().Contain(written, $"{target}: {predicate} is written whole");
                    Slots(queries).Should().Contain(s => s.Presence == false && s.TypeName == type, $"{target}: {predicate} binds its parameter");
                }
            }
        }

        /// <summary>
        /// On Azure <c>REVERSE</c> of a property compared with a parameter, which the plan computes in process where
        /// the conjunct is its own, is written whole beside a term the plan does not read, as before: Azure's filter
        /// keeps nothing of <c>REVERSE(c.s) = @p0</c> where the value holds a character beyond U+FFFF, where Calcite
        /// keeps the document reversed to it (<c>Service.ReverseComparedWithASupplementaryValueKeepsNothing</c>), over
        /// a property the schema keeps to printable ASCII too, and nothing vouches for its <c>!=</c> there.
        /// </summary>
        [Theory]
        [InlineData("REVERSE(JSON_VALUE(c.\"DOC\", '$.s')) = ?", "(REVERSE(c.s) = @p0)")]
        [InlineData("REVERSE(JSON_VALUE(c.\"DOC\", '$.s')) <> ?", "(REVERSE(c.s) != @p0)")]
        [InlineData("REVERSE(JSON_VALUE(c.\"DOC\", '$.p')) = ?", "(REVERSE(c.p) = @p0)")]
        public void AReverseComparedWithAParameterBesideATermThePlanDoesNotReadIsWrittenWholeOnAzure(string comparison, string written)
        {
            var container = TestReasoning.Bind(new CosmosContainerMetadata("reversed", ["/k"]))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                    """
                    { "type": "object", "properties": {
                        "s": { "type": "string" },
                        "p": { "type": "string", "pattern": "^[ -~]*$" },
                        "i": { "type": "integer", "minimum": -1000, "maximum": 1000 } } }
                    """)!))
                .WithServiceTarget(CosmosServiceTarget.Azure);
            var (alone, _) = Plan($"SELECT c.\"id\" FROM reversed AS c WHERE {comparison}", container);
            ReadsInProcess(alone).Should().BeTrue($"{comparison} is Calcite's where the conjunct is the plan's: {alone}");

            var predicate = $"{comparison} OR FLOOR(JSON_VALUE(c.\"DOC\", '$.i' RETURNING INTEGER)) = 0";
            var (plan, queries) = Plan($"SELECT c.\"id\" FROM reversed AS c WHERE {predicate}", container);
            ReadsInProcess(plan).Should().BeFalse($"{predicate} is the translator's: {plan}");
            queries.Single().Sql.Should().Contain(written, $"{predicate} is written whole");
        }

        /// <summary>
        /// The document column compared is computed in process under both targets, with a parameter under each comparison,
        /// in an <c>IN</c> and a <c>NOT IN</c>, with a literal, with a property read as text and with <c>id</c>, and matched by
        /// <c>LIKE</c>, its statement naming the document in no <c>WHERE</c> and holding no slot. Calcite compares the
        /// document's JSON text, which the plan reads as a reading of its own and no row says the service compares, where
        /// the older writer sent the document object, which the service compares with a string as nothing: no document
        /// equal to its own text, every one under <c>&lt;&gt;</c> (a correctness fix). Beside a term the plan does not read,
        /// the condition is the older writer's whole, which writes the comparison as before.
        /// </summary>
        [Fact]
        public void TheDocumentColumnComparedIsComputedInProcess()
        {
            const string Doc = "c.\"DOC\"";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var containers = RenderingInputs.Containers.Select(c => c.WithServiceTarget(target)).ToArray();
                foreach (var predicate in new[] { "=", "<>", "<", "<=", ">", ">=" }.Select(op => $"{Doc} {op} ?").Concat(
                [
                    $"{Doc} IN (?, ?)", $"{Doc} NOT IN (?, ?)", $"{Doc} > ''", $"{Doc} > JSON_VALUE(c.\"DOC\", '$.s')", $"{Doc} > c.\"id\"",
                    $"{Doc} LIKE '{{%'", $"{Doc} LIKE '%}}'",
                ]))
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM ordering AS c WHERE {predicate}", containers);
                    plan.Split('\n').Should().Contain(line => line.TrimStart().StartsWith("Cosmos", System.StringComparison.Ordinal) == false,
                        $"{target}: {predicate} is Calcite's: {plan}");
                    queries.Single().Sql.Should().NotMatchRegex(@"WHERE .*\bc\b(?!\.)", $"{target}: {predicate} sends no comparison of the document");
                    Slots(queries).Should().BeEmpty($"{target}: {predicate} sends no slot of its parameter");
                }

                var (kept, written) = Plan($"SELECT c.\"id\" FROM ordering AS c WHERE {Doc} > ? OR FLOOR(JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)) = 0", containers);
                ReadsInProcess(kept).Should().BeFalse($"{target}: the condition is the older writer's: {kept}");
                written.Single().Sql.Should().Contain("((c > @p0) OR", $"{target}: the condition is written whole");
            }
        }

        /// <summary>
        /// A condition in a select list, a sort key or a grouping key is the older writer's, written whole as before, since
        /// the rendering graph reads filters alone until 3D: so what a filter computes in process as a correctness fix is
        /// sent there under both targets, the document column compared as the document, in an <c>IN</c> or in a
        /// <c>NULLIF</c>, the partition key's <c>VARIANT</c> compared with a parameter, an integer sum compared with one,
        /// and a <c>REAL</c> or <c>DOUBLE</c> comparison with one. Wrong answers left, older than the switch
        /// (<c>TODO.md</c>). A comparison of the document column projected alone is computed in process only against a
        /// parameter: against a literal or another column it is sent as the document, and an <c>IN</c> holding both sends
        /// the literal's equality and computes the parameter's in process. A <c>LIKE</c> of it with a literal pattern may
        /// be sent too.
        /// </summary>
        [Fact]
        public void ASelectListsConditionIsWrittenWholeAsBefore()
        {
            const string Doc = "c.\"DOC\"";
            static string Case(string table, string condition) => $"SELECT c.\"id\", CASE WHEN {condition} THEN 'y' ELSE 'n' END FROM {table} AS c";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var containers = RenderingInputs.Containers.Select(c => c.WithServiceTarget(target)).Append(Kept(target)).ToArray();
                foreach (var (sql, sent) in new[]
                {
                    (Case("ordering", $"{Doc} = ?"), "((NOT IS_NULL(@p1) AND (c = @p0)) ? @p2 : @p3)"),
                    (Case("ordering", $"{Doc} > ''"), "((c > @p0) ? @p1 : @p2)"),
                    (Case("ordering", $"{Doc} IN (?, 'x')"), "(((NOT IS_NULL(@p1) AND (c = @p0)) OR (c = @p2)) ? @p3 : @p4)"),
                    ($"SELECT c.\"id\", COALESCE(NULLIF({Doc}, ?), 'same') FROM ordering AS c", "((NOT IS_NULL(@p1) AND (c = @p0)) ? @p2 : c)"),
                    ($"SELECT c.\"id\" FROM ordering AS c ORDER BY CASE WHEN {Doc} > 'a' THEN 1 ELSE 0 END, c.\"id\"", "((c > @p0) ? @p1 : @p2)"),
                    ($"SELECT CASE WHEN {Doc} <> 'x' THEN 1 ELSE 0 END AS g, COUNT(*) AS n FROM ordering AS c GROUP BY CASE WHEN {Doc} <> 'x' THEN 1 ELSE 0 END",
                        "((IS_DEFINED(c) AND NOT IS_NULL(c) AND (c != @p0)) ? @p1 : @p2)"),
                    (Case("kept", "c.\"$.k\" = ?"), "((NOT IS_NULL(@p1) AND (c.k = @p0)) ? @p2 : @p3)"),
                    (Case("products", "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) + 2147483647 < ?"), "((((IS_NUMBER(c.n) ? c.n : null) + @p0) < @p1) ? @p2 : @p3)"),
                    (Case("products", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING REAL) < ?"), "(((IS_NUMBER(c.x) ? c.x : null) < @p0) ? @p1 : @p2)"),
                    (Case("products", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING DOUBLE) = ?"), "((NOT IS_NULL(@p1) AND ((IS_NUMBER(c.x) ? c.x : null) = @p0)) ? @p2 : @p3)"),
                    ($"SELECT c.\"id\", {Doc} > 'a' FROM ordering AS c", "\"EXPR$1\": (c > @p0)"),
                    ($"SELECT c.\"id\", {Doc} = c.\"id\" FROM ordering AS c", "\"EXPR$1\": (c = c.id)"),
                    ($"SELECT c.\"id\", {Doc} LIKE '{{%' FROM ordering AS c", "\"EXPR$1\": STARTSWITH(c, @p0)"),
                })
                {
                    var (plan, queries) = Plan(sql, containers);
                    ReadsInProcess(plan).Should().BeFalse($"{target}: {sql} is the older writer's: {plan}");
                    queries.Single().Sql.Should().Contain(sent, $"{target}: {sql} is written whole");
                }

                var (alone, _) = Plan($"SELECT c.\"id\", {Doc} = ? FROM ordering AS c", containers);
                ReadsInProcess(alone).Should().BeTrue($"{target}: the comparison projected alone is Calcite's: {alone}");

                var (mixed, split) = Plan($"SELECT c.\"id\", {Doc} IN (?, 'x') FROM ordering AS c", containers);
                ReadsInProcess(mixed).Should().BeTrue($"{target}: the parameter's equality is Calcite's: {mixed}");
                split.Single().Sql.Should().Contain(": (c = @p0)", $"{target}: the literal's equality is sent as the document");
            }
        }

        /// <summary>
        /// The partition key's <c>VARIANT</c> compared with a parameter by <c>=</c> is computed in process under both targets
        /// since the switch, its statement holding no slot: a value bound through Calcite's own driver reaches the slot as it
        /// came, and the service kept the documents holding it, where Calcite keeps no row (a correctness fix).
        /// </summary>
        [Fact]
        public void AVariantComparedWithAParameterIsComputedInProcess()
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var (plan, queries) = Plan("SELECT c.\"id\" FROM kept AS c WHERE c.\"$.k\" = ?", Kept(target));
                ReadsInProcess(plan).Should().BeTrue($"{target}: the equality is Calcite's: {plan}");
                Slots(queries).Should().BeEmpty($"{target}: no slot reads the parameter");
            }
        }

        /// <summary>
        /// An array ordered against a parameter under Production is computed in process since the switch, its statement
        /// holding no slot: the anchored writer sent it bound to the Java collection Calcite holds, which no row says how the
        /// service orders (a correctness fix). Under the emulator it was refused before.
        /// </summary>
        [Fact]
        public void AnArrayOrderedAgainstAParameterIsComputedInProcess()
        {
            var (plan, queries) = Plan("SELECT c.\"id\" FROM dates AS c WHERE JSON_QUERY(c.\"DOC\", '$.x' RETURNING INTEGER ARRAY) < ?", Dates(CosmosServiceTarget.Azure));
            ReadsInProcess(plan).Should().BeTrue("the ordering is Calcite's: " + plan);
            Slots(queries).Should().BeEmpty("no slot reads the parameter");
        }

        /// <summary>
        /// An ordering of a declared string against a parameter beside a <c>CASE</c> whose condition compares the string with
        /// another parameter plans under both targets (check b08, round 1, where the anchored copy handed the facts graph an
        /// anchor and threw): under Production the ordering is anchored and the reader rechecks it; under the emulator's set,
        /// which writes no anchor place, no recheck is recorded.
        /// </summary>
        [Fact]
        public void AnOrderingBesideACaseOverAParameterPlansUnderBothTargets()
        {
            const string Sql = "SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR CASE WHEN JSON_VALUE(c.\"DOC\", '$.s') = ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var (plan, queries) = Plan(Sql, [.. RenderingInputs.Containers.Select(c => c.WithServiceTarget(target))]);
                var comparisons = queries.SelectMany(q => q.Order?.Comparisons ?? []).ToList();
                if (target == CosmosServiceTarget.Azure)
                {
                    ReadsInProcess(plan).Should().BeFalse("the conjunct is the service's: " + plan);
                    comparisons.Should().ContainSingle("the ordering is rechecked").Which.Expression.Should().Be("c.s");
                }
                else
                    comparisons.Should().BeEmpty("no anchor under the emulator: " + plan);
            }
        }

        /// <summary>
        /// An ordering of a declared string against a parameter beside one that stands beneath a <c>NOT</c> or in a
        /// <c>CASE</c>, of printable ASCII or of <c>_etag</c>, is sent under Production, the first anchored and rechecked:
        /// the plan proves it exact for every value with nothing at or above U+D800, the other exact for every value. A lone
        /// surrogate bound to the anchored ordering is sent its bound; bound to the other, which no recheck reaches, it fails
        /// the statement by name. Under the emulator's set, which writes no anchor place, it is computed in process.
        /// </summary>
        [Fact]
        public void AnOrderingIsAnchoredBesideOneBeneathANotOrInACase()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')", A = "JSON_VALUE(c.\"DOC\", '$.a')";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var containers = RenderingInputs.Containers.Select(c => c.WithServiceTarget(target)).ToArray();
                foreach (var sql in new[]
                {
                    $"SELECT c.\"id\" FROM strings AS c WHERE {S} > ? OR NOT ({A} >= ?)",
                    $"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR NOT (c.\"_etag\" >= ?)",
                    $"SELECT c.\"id\" FROM strings AS c WHERE {S} >= ? OR CASE WHEN {A} > ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END",
                })
                {
                    var (plan, queries) = Plan(sql, containers);
                    if (target == CosmosServiceTarget.Emulator)
                    {
                        ReadsInProcess(plan).Should().BeTrue($"{target}: {sql}: no anchor under the emulator: {plan}");
                        continue;
                    }

                    ReadsInProcess(plan).Should().BeFalse($"{target}: {sql} is the service's: {plan}");
                    var query = queries.Single();
                    query.Order!.Comparisons.Should().ContainSingle($"{sql}: the ordering that stands is rechecked").Which.Expression.Should().Be("c.s");
                    CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D", ["?1"] = "m" })).Deferred!.Values.Should().Contain("?0", $"{sql}: the anchored ordering is sent its bound");
                    var bind = () => CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = "m", ["?1"] = "a\uD83D" }));
                    bind.Should().Throw<CosmosExecutionException>(sql).WithMessage("Parameter ?1 holds a lone surrogate*");
                }
            }
        }

        /// <summary>
        /// A lone surrogate bound to a text comparison that <c>AND</c> and <c>OR</c> alone lead to is left for the statement's
        /// issue to send <c>true</c> in its conjunct's place, which the reader rechecks whole, where the conjunct also holds a
        /// text comparison with a parameter the plan leaves beneath a <c>NOT</c>, beneath a truth test but <c>IS TRUE</c> or in
        /// a <c>CASE</c>, under both targets: its entry names the slots of the comparisons that stand alone, the other answered
        /// whole in the recheck as the service answers it, so a lone surrogate bound there fails the statement by name (Chapter
        /// 8.7), as beside a <c>NOT</c> over a literal nothing fails. One the plan moves out, from a <c>NOT</c> over an
        /// <c>IN</c> or from a <c>CASE</c> it reads as the comparison or an <c>AND</c>, stands, and a lone surrogate bound to it
        /// is answered too. Under Production an ordering beside them is sent its bound; under the emulator's set, which writes
        /// no anchor place, that conjunct is computed in process.
        /// </summary>
        [Fact]
        public void ALoneSurrogateIsAnsweredWhereItsComparisonStandsBesideOneBeneathANotOrInACase()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')", A = "JSON_VALUE(c.\"DOC\", '$.a')", W = "JSON_VALUE(c.\"DOC\", '$.w')";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var containers = RenderingInputs.Containers.Select(c => c.WithServiceTarget(target)).ToArray();
                foreach (var (predicate, standing, beneath) in new (string, int[], int?)[]
                {
                    ($"{A} = ? OR NOT ({W} = ?)", [0], 1),
                    ($"{A} = ? OR ({W} = ?) IS NOT TRUE", [0], 1),
                    ($"{A} = ? OR CASE WHEN {W} = ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END", [0], 1),
                    ($"{A} = ? OR NOT ({W} = 'x')", [0], null),
                    ($"{S} > ? OR {A} = ? OR NOT ({W} = ?)", [0, 1], 2),
                    ($"{A} = ? OR NOT ({W} IN (?, 'x'))", [0, 1], null),
                    ($"{A} = ? OR CASE WHEN {W} = ? THEN TRUE ELSE FALSE END", [0, 1], null),
                    ($"CASE WHEN {A} = ? THEN {W} = 'x' ELSE FALSE END OR {S} = ?", [0, 1], null),
                })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM strings AS c WHERE {predicate}", containers);
                    if (target == CosmosServiceTarget.Emulator && predicate.StartsWith(S, System.StringComparison.Ordinal))
                    {
                        ReadsInProcess(plan).Should().BeTrue($"{target}: {predicate}: no anchor under the emulator: {plan}");
                        continue;
                    }

                    ReadsInProcess(plan).Should().BeFalse($"{target}: {predicate} is the service's: {plan}");
                    var query = queries.Single();
                    query.Fallbacks.Should().ContainSingle($"{target}: {predicate}").Which.Recheck.Should().NotBeNull($"{target}: {predicate}: the reader rechecks the conjunct");
                    var count = predicate.Count(ch => ch == '?');
                    Dictionary<string, object?> With(int lone) => Enumerable.Range(0, count).ToDictionary(i => "?" + i, i => (object?)(i == lone ? "a\uD83D" : "m"));
                    foreach (var ordinal in standing)
                        CosmosQueries.Bind(query, new Values(With(ordinal))).Deferred!.Values.Should().Contain("?" + ordinal, $"{target}: {predicate}: ?{ordinal} stands, and the statement can do without it");
                    if (beneath is int other)
                    {
                        var bind = () => CosmosQueries.Bind(query, new Values(With(other)));
                        bind.Should().Throw<CosmosExecutionException>($"{target}: {predicate}").WithMessage($"Parameter ?{other} holds a lone surrogate*");
                    }
                }
            }
        }

        /// <summary>
        /// A clause above a filter is decided by the statement the filter sends: where the conjunct holding an anchored
        /// ordering is one its siblings imply, the text sent leaves it out, records no recheck, and a count above it is
        /// the service's under Production; where the ordering is sent, the reader rechecks it, and the count is made in
        /// process over the rows it keeps. Each statement is the one the plan's converter generates.
        /// </summary>
        [Fact]
        public void AClauseAboveAFilterIsDecidedByTheStatementItSends()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            (string Plan, CosmosQuery Query) Generated(string sql)
            {
                var planned = RenderingInputs.Differential("switch", [sql], [Kept(CosmosServiceTarget.Azure)]).Single().Plan();
                var cosmos = PlanDigests.Subtrees(planned, n => n is CosmosRel).Single();
                return (RelOptUtil.toString(planned), Adapter.Rel.Convert.CosmosConverters.GenerateQuery(cosmos, cosmos.getCluster().getRexBuilder()).Query);
            }

            var (left, leftQuery) = Generated($"SELECT COUNT(*) FROM kept AS c WHERE ({T} > ? OR {T} IS NOT NULL) AND {T} = 'apple'");
            left.Should().Contain("CosmosAggregate", "the conjunct holding the ordering is left out of the text sent: " + left).And.NotContain("ClrCursorAggregate");
            leftQuery.Sql.Should().Be("SELECT COUNT(1) AS \"EXPR$0\" FROM kept c WHERE (c.t = @p0)");
            leftQuery.Order.Should().BeNull("nothing sent is rechecked");

            var (sent, sentQuery) = Generated($"SELECT COUNT(*) FROM kept AS c WHERE {T} > ? AND {T} IS NOT NULL");
            sent.Should().Contain("ClrCursorAggregate", "the ordering sent is rechecked, so the count is made over the rows the reader keeps: " + sent);
            sentQuery.Order!.Comparisons.Should().ContainSingle();
        }

        /// <summary>
        /// A statement whose text leaves out a parameter Calcite's plan reads is generated on a thread its plan was not made
        /// on, the metadata query its cluster planned with invalidated, as one whose text names the parameter is, and still
        /// converts the parameter: which parameters Calcite's plan of the subtree reads is asked of the programs its nodes
        /// hold, simplified over no predicate of the rows beneath, as Calcite's own <c>Calc</c> over a scan, a page or
        /// another <c>Calc</c> is.
        /// </summary>
        [Fact]
        public void AStatementLeavingAParameterOutIsGeneratedOnAThreadItWasNotPlannedOn()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            foreach (var (sql, sent, unsent) in new[]
            {
                ($"SELECT c.\"id\" FROM kinds AS c WHERE (CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) = ? OR {T} IS NOT NULL) AND {T} = 'x'", "WHERE (c.t = @p0)", 1),
                ($"SELECT c.\"id\" FROM kinds AS c WHERE {T} = ?", "WHERE (NOT IS_NULL(@p1) AND (c.t = @p0))", 0),
            })
            {
                var planned = RenderingInputs.Differential("switch", [sql], [Kinds(CosmosServiceTarget.Azure)]).Single().Plan();
                var cosmos = PlanDigests.Subtrees(planned, n => n is CosmosRel).Single();
                cosmos.getCluster().invalidateMetadataQuery();
                CosmosQuery? query = null;
                System.Exception? failure = null;
                var thread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        query = Adapter.Rel.Convert.CosmosConverters.GenerateQuery(cosmos, cosmos.getCluster().getRexBuilder()).Query;
                    }
                    catch (System.Exception e)
                    {
                        failure = e;
                    }
                });
                thread.Start();
                thread.Join();

                failure.Should().BeNull(sql);
                query!.Value.Sql.Should().EndWith(sent, sql);
                (query.Value.Unsent ?? []).Should().HaveCount(unsent, $"{sql}: Calcite's plan reads the parameter the text leaves out");
            }
        }

        /// <summary>
        /// Arithmetic over a number, and a numeric function of one, compared with a parameter are computed in process under
        /// both targets, as against a literal, the plan proving no form of a computed number yet: a sum over an integer the
        /// schema bounds within ±100, which cannot wrap, among them, its statement holding no slot. A <c>TINYINT</c>
        /// equality with a parameter is sent over a property the schema declares an integer, and computed in process over
        /// one it declares nothing of, which may hold a number with a point below 0.
        /// </summary>
        [Fact]
        public void ArithmeticAndATinyintEqualityThePlanProvesNoFormOfAreComputedInProcess()
        {
            const string N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)", D = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING DOUBLE)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kinds(target);
                foreach (var predicate in new[] { $"{N} + 1 > ?", $"{N} + 1 > 5", $"{D} * 2 > ?", $"ROUND({D}) = ?", $"ABS({N}) > ?", "JSON_VALUE(c.\"DOC\", '$.u' RETURNING TINYINT) = ?" })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE {predicate}", container);
                    plan.Should().Contain("ClrCursorCalc", $"{target}: {predicate} is Calcite's: {plan}");
                    queries.Single().Sql.Should().NotContainAny(["+", "*", "ROUND", "ABS", "= @p"], $"{target}: {predicate} sends at most a presence");
                    Slots(queries).Should().BeEmpty($"{target}: {predicate} sends no slot of its parameter");
                }

                var (sent, sentQueries) = Plan("SELECT c.\"id\" FROM kinds AS c WHERE JSON_VALUE(c.\"DOC\", '$.n' RETURNING TINYINT) = ?", container);
                ReadsInProcess(sent).Should().BeFalse($"{target}: the equality over a declared integer is the service's: {sent}");
                sentQueries.Single().Sql.Should().Contain("(c.n = @p0)", $"{target}");
            }
        }

        /// <summary>
        /// A remainder compared is computed in process under both targets, against a literal or a parameter, by a zero
        /// divisor and over a <c>BIGINT</c> divisor, whose type the remainder takes, as the rows measured for the service's
        /// <c>%</c> say: they part from Calcite over a number, and no key of a number has a magnitude yet, so the plan
        /// proves no form of one and sends only the path's presence, which Calcite's null over an absent path implies.
        /// Selected, a remainder is still written as the service's <c>%</c>, as every arithmetic operator in a column is
        /// until the column's own reading decides it (<c>TODO.md</c>).
        /// </summary>
        [Fact]
        public void ARemainderComparedIsComputedInProcessByTheRowsMeasuredForPercent()
        {
            const string N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)", B = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING BIGINT)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kinds(target);
                foreach (var predicate in new[] { $"MOD({N}, 3) = 1", $"MOD({N}, 3) = ?", $"MOD({N}, CAST(? AS INTEGER)) = 1", $"MOD({N}, 0) = 0", $"MOD({B}, CAST(2 AS BIGINT)) = 0" })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE {predicate}", container);
                    plan.Should().Contain("ClrCursorCalc", $"{target}: {predicate} is Calcite's: {plan}");
                    queries.Single().Sql.Should().NotContain("%", $"{target}: {predicate} sends no remainder").And.Contain("IS_DEFINED(c.n)", $"{target}: {predicate} sends the presence it implies");
                    Slots(queries).Should().BeEmpty($"{target}: {predicate} sends no slot of its parameter");
                }

                var (selected, selectedQueries) = Plan($"SELECT MOD({N}, 3) FROM kinds AS c", container);
                selectedQueries.Single().Sql.Should().Contain("% @p0)", $"{target}: the selected remainder is written as the service's %: {selected}");
            }
        }

        /// <summary>
        /// The manual's example of parameters (Chapter 8.7) is sent whole under both targets, its sort and its page among it,
        /// over a container whose schema declares <c>category</c> a string; the partition key column compared with a
        /// parameter in its place is computed in process, and the sort and the page with it.
        /// </summary>
        [Fact]
        public void TheManualsExampleOfParametersIsSentWhole()
        {
            const string Tail = " AND JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > ? ORDER BY c.\"_ts\" DESC OFFSET ? ROWS FETCH NEXT ? ROWS ONLY";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var products = TestReasoning.Bind(new CosmosContainerMetadata("products", ["/category"]))
                    .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "properties": { "category": { "type": "string" } } }""")!))
                    .WithServiceTarget(target);
                var (plan, queries) = Plan("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.category') = ?" + Tail, products);
                ReadsInProcess(plan).Should().BeFalse($"{target}: the example is the service's: {plan}");
                queries.Single().Sql.Should().EndWith("WHERE ((c.category = @p0) AND (c.price > @p1)) ORDER BY c._ts DESC OFFSET @p2 LIMIT @p3", $"{target}");

                var (key, _) = Plan("SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" = ?" + Tail, products);
                ReadsInProcess(key).Should().BeTrue($"{target}: the partition key column compared with a parameter is Calcite's: {key}");
            }
        }

        /// <summary>
        /// A truth test of a comparison with a parameter, and <c>IS DISTINCT FROM</c> a parameter, are sent under Production
        /// where the plan proves a form of them, as against a literal (Chapter 8.4); <c>IS NOT DISTINCT FROM</c> one is
        /// computed in process, as against a literal. That is each as it reaches this harness's plan; through a
        /// connection Calcite rewrites both distinctness tests first
        /// (<c>CosmosConnectionPlanningTests.ADistinctnessTestOfAParameterLeavesItsNullTestToTheOlderWriter</c>).
        /// </summary>
        [Fact]
        public void ATruthTestOfAComparisonWithAParameterIsSentWhereThePlanProvesAFormOfIt()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')", N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)";
            var container = Kinds(CosmosServiceTarget.Azure);
            foreach (var predicate in new[] { $"({T} = ?) IS TRUE", $"({T} = ?) IS NOT TRUE", $"({T} = ?) IS FALSE", $"({N} > ?) IS NOT FALSE", $"{N} IS DISTINCT FROM ?" })
            {
                var (plan, queries) = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE {predicate}", container);
                ReadsInProcess(plan).Should().BeFalse($"{predicate} is the service's: {plan}");
                Slots(queries).Should().Contain(s => s.Presence == false, predicate);
            }

            foreach (var predicate in new[] { $"{N} IS NOT DISTINCT FROM ?", $"{N} IS NOT DISTINCT FROM 5" })
                Plan($"SELECT c.\"id\" FROM kinds AS c WHERE {predicate}", container).Plan.Should().Contain("ClrCursorCalc", $"{predicate} is Calcite's");
        }

        /// <summary>
        /// A calendar date's plain cast compared with a parameter in a condition of a <c>CASE</c> in a select list, a grouping
        /// key or a sort key is still written on the stored strings under both targets, the parameter's slot carrying the
        /// stored form, as the manual says (Chapter 15.3): a projected condition is written by the adapter's older writer.
        /// </summary>
        [Fact]
        public void ADateCastComparedWithAParameterInAProjectedCaseIsWrittenOnTheStoredStrings()
        {
            const string Case = "CASE WHEN CAST(JSON_VALUE(c.\"DOC\", '$.d') AS DATE) = CAST(? AS DATE) THEN 1 ELSE 0 END";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
                foreach (var sql in new[]
                {
                    $"SELECT c.\"id\", {Case} FROM kept AS c",
                    $"SELECT COUNT(*) FROM kept AS c GROUP BY {Case}",
                    $"SELECT c.\"id\" FROM kept AS c ORDER BY {Case}",
                })
                    Slots(Plan(sql, Kept(target)).Queries).Select(s => s.Form).Should().Contain(CosmosTemporalForms.Iso8601Date, $"{target}: {sql} writes the stored spelling");
        }

        /// <summary>
        /// A lone surrogate bound to a text comparison beneath a truth test is sent through the fallback where the test is
        /// <c>IS TRUE</c>, the comparison standing as it is, and fails the statement by name beneath any other, where no
        /// recheck reaches, as the manual says (Chapter 8.7); a parameter a projected <c>CASE</c> leaves out is converted
        /// when the statement is bound, a page past the last row among the statements that answer no rows in Calcite.
        /// </summary>
        [Fact]
        public void WhatALoneSurrogateOrAValueLeftOutMeetsBeneathATruthTestOrAPage()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            var container = Kinds(CosmosServiceTarget.Azure);
            var standing = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE ({T} = ?) IS TRUE", container).Queries.Single();
            CosmosQueries.Bind(standing, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D" })).Deferred!.Values.Should().Contain("?0", "IS TRUE is the comparison as it stands");
            foreach (var test in new[] { "IS NOT TRUE", "IS FALSE" })
            {
                var query = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE ({T} = ?) {test}", container).Queries.Single();
                var bind = () => CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D" }));
                bind.Should().Throw<CosmosExecutionException>(test).WithMessage("Parameter ?0 holds a lone surrogate*");
            }

            var paged = Plan($"SELECT c.\"id\", CASE WHEN (CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) = ? OR {T} IS NOT NULL) AND {T} = 'x' THEN 1 ELSE 0 END FROM kinds AS c "
                + "ORDER BY c.\"_ts\" OFFSET 50 ROWS FETCH FIRST 5 ROWS ONLY", container).Queries.Single();
            paged.Unsent.Should().ContainSingle("the parameter the text leaves out is Calcite's plan's");
            var converted = () => CosmosQueries.Bind(paged, new Values(new Dictionary<string, object?> { ["?0"] = "abc" }));
            converted.Should().Throw<CosmosExecutionException>("the value is converted before anything is read").WithMessage("Parameter ?0 cannot be converted to its type, INTEGER, *");
        }

        /// <summary>
        /// A text comparison with a parameter alone is sent with a fallback entry under both targets, so a lone surrogate
        /// bound to it is left for the statement's issue to send <c>true</c> in its place; in a conjunct the translator keeps,
        /// beside a <c>UUID</c> cast compared with a parameter or a stored date's <c>SAFE_CAST</c>, it carries none, and the
        /// value fails the statement by name where Calcite answers.
        /// </summary>
        [Fact]
        public void ALoneSurrogateFailsByNameInAConjunctTheTranslatorKeeps()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kept(target);
                var alone = Plan($"SELECT c.\"id\" FROM kept AS c WHERE {T} = ?", container).Queries.Single();
                alone.Fallbacks.Should().NotBeNullOrEmpty($"{target}: the comparison is the rendering graph's");
                CosmosQueries.Bind(alone, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D" })).Deferred!.Values.Should().Contain("?0", $"{target}: the statement can do without the value");

                foreach (var (predicate, other) in new (string, object)[]
                {
                    ($"{T} = ? OR CAST(JSON_VALUE(c.\"DOC\", '$.ref') AS UUID) = ?", org.apache.calcite.util.UuidValue.fromString("0e984725-c51c-4bf4-9960-e1c80e27aba0")),
                    ($"{T} = ? OR SAFE_CAST(JSON_VALUE(c.\"DOC\", '$.d') AS DATE) = ?", java.lang.Integer.valueOf(19782)),
                })
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM kept AS c WHERE {predicate}", container);
                    ReadsInProcess(plan).Should().BeFalse($"{target}: {predicate} is the translator's: {plan}");
                    var query = queries.Single();
                    query.Fallbacks.Should().BeNullOrEmpty($"{target}: {predicate} carries no fallback entry");
                    var bind = () => CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D", ["?1"] = other }));
                    bind.Should().Throw<CosmosExecutionException>($"{target}: {predicate}").WithMessage("Parameter ?0 holds a lone surrogate*");
                }
            }
        }

        /// <summary>
        /// Under the emulator's set a text ordering against a parameter is computed in process over a path declared to hold
        /// printable ASCII alone, its statement holding no slot of the parameter, since the parameter may hold U+0000, which
        /// the emulator's order moves; an equality with one is sent in the emulator's spelling, and on Azure the ordering is
        /// sent as it is.
        /// </summary>
        [Fact]
        public void AnOrderingAgainstAParameterIsMadeInProcessOnTheEmulatorWhateverThePathsPattern()
        {
            const string A = "JSON_VALUE(c.\"DOC\", '$.a')";
            var emulator = RenderingInputs.Containers.Select(c => c.WithServiceTarget(CosmosServiceTarget.Emulator)).ToArray();
            var (ordered, orderedQueries) = Plan($"SELECT c.\"id\" FROM strings AS c WHERE {A} > ?", emulator);
            ReadsInProcess(ordered).Should().BeTrue("the emulator's ordering is Calcite's: " + ordered);
            Slots(orderedQueries).Should().BeEmpty("no slot reads the parameter");

            var (equal, equalQueries) = Plan($"SELECT c.\"id\" FROM strings AS c WHERE {A} = ?", emulator);
            ReadsInProcess(equal).Should().BeFalse("the emulator's equality is the service's: " + equal);
            equalQueries.Single().Stored.Should().NotBeNullOrEmpty("the value is sent in the emulator's spelling");

            var (azure, azureQueries) = Plan($"SELECT c.\"id\" FROM strings AS c WHERE {A} > ?", [.. RenderingInputs.Containers.Select(c => c.WithServiceTarget(CosmosServiceTarget.Azure))]);
            ReadsInProcess(azure).Should().BeFalse("Azure's ordering is the service's: " + azure);
            azureQueries.Single().Sql.Should().Contain("(c.a > @p0)");
        }

        /// <summary>
        /// A comparison with a parameter licenses beside it what its reading finds there whatever the parameter is bound to,
        /// and only where the facts graph reads the reading exactly, as a literal's does: the path's null test is deleted
        /// beside one through the text, an anchored ordering the reader rechecks among them, and sent beside one through a
        /// typed number; a disjunction holding one is deleted where the literal beside it decides another arm and the
        /// comparison is read exactly, and sent where it is not; where the reading finds nothing the comparison is UNKNOWN,
        /// so beneath a <c>NOT</c> it keeps nothing beside the path's null; and the discriminator compared with a parameter
        /// lowers no comparison onto the form a kind declares, where one compared with the kind does. Through what the reading
        /// finds it licenses what the declaration says of a document whose path is so: the branch the path's presence guards,
        /// whose value is deleted beside it and whose stored form a comparison beside it and one in its arm are lowered onto,
        /// and over a path declared the text <c>true</c> or the boolean, that the text of one is <c>true</c>.
        /// </summary>
        [Fact]
        public void AComparisonWithAParameterLicensesWhatItsReadingFindsWhateverIsBound()
        {
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')", N = "JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER)", Kind = "JSON_VALUE(c.\"DOC\", '$.kind')";
            const string Ref = "CAST(JSON_VALUE(c.\"DOC\", '$.ref') AS UUID) = UUID '0e984725-c51c-4bf4-9960-e1c80e27aba0'";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kinds(target);
                (string Plan, CosmosQuery Query) Of(string predicate)
                {
                    var (plan, queries) = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE {predicate}", container);
                    return (plan, queries.Single());
                }

                // The sibling a deletion rests on.
                var (plan, query) = Of($"{T} = ? AND {T} IS NOT NULL");
                ReadsInProcess(plan).Should().BeFalse($"{target}: {plan}");
                query.Sql.Should().Contain("(c.t = @p0)", $"{target}").And.NotContain("IS_DEFINED(c.t)", $"{target}: the null test is implied whatever is bound");

                (plan, query) = Of($"{T} > ? AND {T} IS NOT NULL");
                ReadsInProcess(plan).Should().Be(target == CosmosServiceTarget.Emulator, $"{target}: {plan}");
                if (target == CosmosServiceTarget.Azure)
                {
                    query.Sql.Should().Contain("(c.t > @p0)").And.NotContain("IS_DEFINED(c.t)", "the reader keeps only rows the anchored ordering is true of");
                    query.Order!.Comparisons.Should().ContainSingle("the ordering is rechecked");
                }
                else
                    query.Sql.Should().Contain("IS_DEFINED(c.t)", "the ordering is Calcite's, and the null test is sent");

                (plan, query) = Of($"{N} = ? AND JSON_VALUE(c.\"DOC\", '$.n') IS NOT NULL");
                ReadsInProcess(plan).Should().BeFalse($"{target}: {plan}");
                query.Sql.Should().Contain("(c.n = @p0)", $"{target}").And.Contain("IS_DEFINED(c.n)", $"{target}: a typed number is read coarsely, so the null test is sent");

                // The candidate deleted.
                (_, query) = Of($"({T} = ? OR {T} IS NOT NULL) AND {T} = 'x'");
                query.Sql.Should().EndWith("WHERE (c.t = @p0)", $"{target}: the disjunction is implied whatever is bound");
                Slots([query]).Should().BeEmpty($"{target}: nothing sent reads the parameter");

                (plan, query) = Of($"({N} = ? OR {T} IS NOT NULL) AND {T} = 'x'");
                ReadsInProcess(plan).Should().BeFalse($"{target}: {plan}");
                query.Sql.Should().Contain("(c.n = @p0)", $"{target}: a disjunction holding a comparison read coarsely is sent");

                // A lowering, and the facts a later round's comparison rests on.
                Of($"{Kind} = ? AND {Ref}").Query.Sql.Should().Contain("(c.kind = @p0)", $"{target}").And.NotContain("c.ref", $"{target}: no value of the kind is known, so no form is");
                Of($"{Kind} = 'x' AND {Ref}").Query.Sql.Should().Contain("(c.ref = @p1)", $"{target}: the kind's form is declared");

                (plan, query) = Of($"{Kind} = 'x' AND JSON_VALUE(c.\"DOC\", '$.label') = ?");
                ReadsInProcess(plan).Should().BeFalse($"{target}: {plan}");
                query.Sql.Should().Contain("(c.label = @p1)", $"{target}: beside the kind the label is a string");

                (plan, query) = Of("JSON_VALUE(c.\"DOC\", '$.num' RETURNING INTEGER) = 2 AND JSON_VALUE(c.\"DOC\", '$.label') = ?");
                ReadsInProcess(plan).Should().BeTrue($"{target}: the number is read coarsely, and no later round rests on it: {plan}");
                Slots([query]).Should().BeEmpty($"{target}: no slot reads the parameter");

                // Where the reading finds nothing, UNKNOWN; and what the declaration says where it finds something.
                Of($"NOT ({T} = ?) AND {T} IS NULL").Query.SendsNothing.Should().BeTrue($"{target}: over a null the comparison is UNKNOWN, as its negation is");
                Of("JSON_VALUE(c.\"DOC\", '$.flag' RETURNING BOOLEAN) = ? AND JSON_VALUE(c.\"DOC\", '$.flag') = 'true'").Query.Sql.Should()
                    .EndWith("WHERE (c.flag = @p0)", $"{target}: a flag the reading finds is true, whose text is so");

                var labelled = Labelled(target);
                const string Label = "JSON_VALUE(c.\"DOC\", '$.label')";
                foreach (var (predicate, sent) in new[]
                {
                    ($"{Label} = ? AND {Kind} = 'x'", "WHERE (c.label = @p0)"),
                    ($"{Label} = ? AND {Kind} IS NOT NULL", "WHERE (c.label = @p0)"),
                    ($"{Label} = ? AND {Ref}", "WHERE ((c.label = @p0) AND (c.ref = @p1))"),
                    ($"CASE WHEN {Label} = ? THEN {Ref} ELSE FALSE END", "WHERE ((c.label = @p0) AND (c.ref = @p1))"),
                    ($"{Kind} = ? AND {Ref}", null),
                })
                {
                    var (guarded, queries) = Plan($"SELECT c.\"id\" FROM labelled AS c WHERE {predicate}", labelled);
                    if (sent is null)
                        queries.Single().Sql.Should().NotContain("c.ref", $"{target}: {predicate}: the kind's presence is no guard");
                    else
                    {
                        ReadsInProcess(guarded).Should().BeFalse($"{target}: {guarded}");
                        queries.Single().Sql.Should().EndWith(sent, $"{target}: {predicate}: the label is there, so its branch is");
                    }
                }
            }
        }

        /// <summary>
        /// A parameter the text sent leaves out is still read, as Calcite's plan reads it: bound to a value Calcite cannot
        /// convert to its type the statement fails by name before anything is sent, and bound to one it can, or to a string no
        /// target can be sent, it is sent as it is written, without it. So left out by a conjunct its siblings imply, through a
        /// text's cast and a boolean alike, by one the declaration alone implies, the whole of the <c>WHERE</c>, beneath an
        /// aggregate and in a point read, and by a condition of a projected <c>CASE</c>: its first or a later one, one of a
        /// <c>CASE</c> in its arm, and one whose own <c>CASE</c> reads the parameter in an arm, as one the text names is
        /// converted wherever it stands. One Calcite's own simplifier takes out of what it evaluates, beside the same test, in
        /// a filter above too, and beside a column of a type that holds no null, Calcite's plan reads nowhere, and neither
        /// does the adapter; nor does it read an interval's, whose null test Calcite's code answers without it, or a null.
        /// </summary>
        [Fact]
        public void AParameterTheTextLeavesOutFailsByNameWhereCalciteCannotConvertIt()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')", T = "JSON_VALUE(c.\"DOC\", '$.t')";
            const string Cast = "CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) = ?", Flag = "JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN) = ?";
            // A bare ? in an arm does not plan, so the parameter is typed by a cast.
            const string Arm = "CAST(JSON_VALUE(c.\"DOC\", '$.n') AS INTEGER) = CAST(? AS INTEGER)";
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var container = Kinds(target);
                foreach (var (sql, sent, type) in new[]
                {
                    ($"SELECT c.\"id\" FROM kinds AS c WHERE ({Cast} OR {T} IS NOT NULL) AND {T} = 'x'", "WHERE (c.t = @p0)", "INTEGER"),
                    ($"SELECT c.\"id\" FROM kinds AS c WHERE ({Flag} OR {T} IS NOT NULL) AND {T} = 'x'", "WHERE (c.t = @p0)", "BOOLEAN"),
                    ($"SELECT c.\"id\" FROM kinds AS c WHERE {Cast} OR {S} IS NOT NULL", "FROM kinds c", "INTEGER"),
                    ($"SELECT COUNT(*) FROM kinds AS c WHERE ({Cast} OR {T} IS NOT NULL) AND {T} = 'x'", "WHERE (c.t = @p0)", "INTEGER"),
                    ($"SELECT c.\"id\" FROM kinds AS c WHERE c.\"id\" = 'a' AND c.\"$.k\" = 'p' AND ({Cast} OR {S} IS NOT NULL)", "WHERE ((c.id = @p0) AND (c.k = @p1))", "INTEGER"),
                    ($"SELECT c.\"id\", CASE WHEN ({Cast} OR {T} IS NOT NULL) AND {T} = 'x' THEN 1 ELSE 0 END FROM kinds AS c", "FROM kinds c", "INTEGER"),
                    ($"SELECT c.\"id\", CASE WHEN ({Flag} OR {T} IS NOT NULL) AND {T} = 'x' THEN 1 ELSE 0 END FROM kinds AS c", "FROM kinds c", "BOOLEAN"),
                    ($"SELECT c.\"id\", CASE WHEN {T} = 'y' THEN 1 WHEN ({Cast} OR {T} IS NOT NULL) AND {T} = 'x' THEN 2 ELSE 0 END FROM kinds AS c", "FROM kinds c", "INTEGER"),
                    ($"SELECT SUM(CASE WHEN {T} = 'y' THEN 1 WHEN {T} = 'z' THEN 3 WHEN ({Flag} OR {T} IS NOT NULL) AND {T} = 'x' THEN 2 ELSE 0 END) FROM kinds AS c", "FROM kinds c", "BOOLEAN"),
                    ($"SELECT c.\"id\", CASE WHEN {T} = 'x' THEN CASE WHEN ({Arm} OR {T} IS NOT NULL) AND {T} = 'x' THEN 2 ELSE 1 END ELSE 0 END FROM kinds AS c", "FROM kinds c", "INTEGER"),
                    ($"SELECT c.\"id\", CASE WHEN (CASE WHEN {S} = 'a' THEN {Arm} ELSE TRUE END OR {T} IS NOT NULL) AND {T} = 'x' THEN 1 ELSE 0 END FROM kinds AS c", "FROM kinds c", "INTEGER"),
                })
                {
                    var (plan, queries) = Plan(sql, container);
                    ReadsInProcess(plan).Should().BeFalse($"{target}: {sql}: {plan}");
                    var query = queries.Single();
                    query.Sql.Should().EndWith(sent, $"{target}: {sql}");
                    Slots(queries).Should().BeEmpty($"{target}: {sql}: the text leaves the parameter out");

                    foreach (var refused in new object[] { "abc", java.lang.Double.valueOf(double.NaN) })
                    {
                        var bind = () => CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = refused }));
                        bind.Should().Throw<CosmosExecutionException>($"{target}: {sql} bound to {refused}").WithMessage($"Parameter ?0 cannot be converted to its type, {type}, *");
                    }

                    foreach (var taken in new[] { type == "BOOLEAN" ? java.lang.Boolean.TRUE : java.lang.Integer.valueOf(5), (object?)null })
                        CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = taken })).Parameters.Should().Equal(query.Parameters, $"{target}: {sql} bound to {taken}");
                }

                foreach (var (filtered, predicate) in new[]
                {
                    ("kinds", $"({Cast} OR {T} = 'x') AND {T} = 'x'"),
                    ("kinds", $"{Cast} OR c.\"id\" IS NOT NULL"),
                    ($"(SELECT * FROM kinds AS c WHERE ({Cast} OR {T} IS NOT NULL) AND {T} = 'x')", $"{T} IS NOT NULL"),
                })
                {
                    var query = Plan($"SELECT c.\"id\" FROM {filtered} AS c WHERE {predicate}", container).Queries.Single();
                    Slots([query]).Should().BeEmpty($"{target}: {predicate}");
                    CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = "abc" })).Parameters.Should().Equal(query.Parameters, $"{target}: {predicate}: Calcite's plan reads no parameter");
                }

                foreach (var (test, taken) in new (string, object?)[] { ("CAST(? AS INTERVAL DAY) IS NULL", null), ("CAST(? AS INTERVAL DAY) IS NOT NULL", "abc"), ("CAST(? AS ROW(a INTEGER)) IS NULL", null) })
                {
                    var query = Plan($"SELECT c.\"id\", CASE WHEN ({test} OR {T} IS NOT NULL) AND {T} = 'x' THEN 1 ELSE 0 END FROM kinds AS c", container).Queries.Single();
                    Slots([query]).Should().BeEmpty($"{target}: {test}");
                    query.Unsent.Should().ContainSingle($"{target}: {test}: Calcite's plan holds the parameter");
                    CosmosQueries.Bind(query, new Values(new Dictionary<string, object?> { ["?0"] = taken })).Parameters.Should().Equal(query.Parameters, $"{target}: {test} bound to {taken}");
                }

                var text = Plan($"SELECT c.\"id\" FROM kinds AS c WHERE ({T} = ? OR {T} IS NOT NULL) AND {T} = 'x'", container).Queries.Single();
                Slots([text]).Should().BeEmpty($"{target}");
                CosmosQueries.Bind(text, new Values(new Dictionary<string, object?> { ["?0"] = "a\uD83D" })).Parameters.Should().Equal(text.Parameters, $"{target}: a value not sent need not be one a target can be sent");
            }
        }

        /// <summary>A data context holding nothing but the values a run supplies.</summary>
        sealed class Values(Dictionary<string, object?> values) : org.apache.calcite.DataContext
        {

            public org.apache.calcite.schema.SchemaPlus getRootSchema() => null!;

            public org.apache.calcite.adapter.java.JavaTypeFactory getTypeFactory() => null!;

            public org.apache.calcite.linq4j.QueryProvider getQueryProvider() => null!;

            public object get(string name) => values.TryGetValue(name, out var value) ? value! : null!;

        }

    }

}
