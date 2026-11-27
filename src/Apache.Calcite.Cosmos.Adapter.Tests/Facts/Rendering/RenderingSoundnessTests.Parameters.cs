using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Adapter.Tests.Infrastructure;
using Apache.Calcite.Cosmos.Facts;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using Apache.Calcite.Extensions.Runtime;

using Eggnog;

using FluentAssertions;

using Microsoft.Azure.Cosmos;

using Xunit;

namespace Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering
{

    public sealed partial class RenderingSoundnessTests
    {

        /// <summary>The property each document of line 35 carries its own number in, which no statement reads: the row the reader returns.</summary>
        const string Row = "line35";

        /// <summary>
        /// Line 35 (3B): no form S chooses for a conjunct holding a parameter has a witness. The differential's statements with
        /// parameters and a generated population — each reading of a declaration of the differential's containers and of
        /// <see cref="Bounded"/>'s, casts of the accessor, the service's <c>_ts</c> and computed places among them, compared
        /// with a parameter by each operator, bare and beneath a <c>NOT</c> — planned under Production and the emulator's set with every conjunct S's.
        /// Each statement's forms are printed and built into the statement a plan sends, and run through the real
        /// reader, <see cref="CosmosCursors"/>, with each parameter bound to every witness of its type and to each value the
        /// bundle's cells set it to, over documents drawn from the cells and the witnesses that the declaration allows; a
        /// canned executor answers each statement the reader sends by its model of the service, the form the text reads back
        /// as (<see cref="CosmosSqlFormReader"/>) evaluated by <see cref="CosmosEval"/> on the set's target. What the reader
        /// keeps, beside every residual conjunct Calcite's own filter above holds, must be exactly what Calcite in process
        /// keeps, the parameter bound as Calcite's own driver binds it: an anchored form for an anchor value, its bound and the
        /// reader's recheck for a value that is no anchor, and the fallback and the recheck for a value no target can be sent.
        /// A document Calcite raises on is set aside (decision 2). A statement that fails by name is counted apart on a value
        /// no target can be sent in a slot no fallback entry and no anchored comparison of the plan names, and on a value
        /// Calcite cannot convert (spec §8.3 items 11 and 12); where the plan names every slot holding a value no target can
        /// be sent, it promised an answer, and a failure is a witness; those records are held to each form printed by the grown
        /// round trip (<see cref="RenderingPrinterTests.Recorded"/>). A parameter of a type S places no comparison of is held
        /// to be bound in no value slot, and its statement judged with it bound to null and, a <c>DECIMAL</c> or a
        /// <c>REAL</c>, to numbers, which Calcite's filter above alone reads. <see cref="IrEval"/>, the model the soundness
        /// lines judge by, is held to Calcite on every document it measures.
        /// </summary>
        [Fact]
        public void NoParameterFormHasAWitness()
        {
            var tally = Parameterised(ParameterPopulation);
            TestContext.Current.TestOutputHelper?.WriteLine(tally.ToString());
            foreach (var line in tally.Unasked.Concat(tally.UnmeasuredBy.OrderByDescending(u => u.Value).Take(20).Select(u => $"{u.Value} unmeasured: {u.Key}")))
                TestContext.Current.TestOutputHelper?.WriteLine("  " + line);
            foreach (var line in tally.Witnesses.Concat(tally.Parted).Take(40))
                TestContext.Current.TestOutputHelper?.WriteLine("  " + line);

            (tally.Sent, tally.RoundTrips, tally.Judged, tally.Reissued, tally.FellBack).Should().Match<(int, int, int, int, int)>(t => t.Item1 > 0 && t.Item2 > 0 && t.Item3 > 0 && t.Item4 > 0 && t.Item5 > 0,
                "statements S sends are judged, their forms held to their records, among them values sent their bound and values sent the fallback");
            tally.Unplanned.Concat(tally.Unasked).Concat(tally.Uncompiled).Should().BeEmpty("every statement is planned, asked of S and compiled by Calcite alone");
            tally.Unmeasured.Should().Be(0, "no document any statement sends is one the model of the service cannot answer");
            tally.Witnesses.Should().BeEmpty();
            tally.Parted.Should().BeEmpty("the model the soundness lines judge by agrees with Calcite wherever it measures");
        }

        /// <summary>
        /// A reading of a number or a boolean cast to unsized text, which the loader reads as the reading itself, the cast
        /// dropped over an accessor (<c>CosmosRexShapes.StripRedundantTextCast</c>): compared with a parameter, beneath a
        /// function and matched by <c>LIKE</c>, line 35's judge judges each statement, <see cref="IrEval"/> reading the
        /// reading as the text Calcite's cast writes, and finds no witness, the model agreeing with Calcite on every document.
        /// </summary>
        [Fact]
        public void AReadingCastToTextIsJudgedAsCalciteCastsIt()
        {
            static string Cast(string path, string type) => $"CAST(JSON_VALUE(c.\"DOC\", '$.{path}' RETURNING {type}) AS VARCHAR)";
            var (j, b) = (Cast("j", "INTEGER"), Cast("b", "BOOLEAN"));
            string[] sql =
            [
                .. new (string Container, string Reading)[] { ("bounded", j), ("bounded", Cast("i", "BIGINT")), ("bounded", Cast("x", "DOUBLE")), ("bounded", Cast("x", "FLOAT")), ("ordering", b) }
                    .SelectMany(r => new[] { $"{r.Reading} = ?", $"{r.Reading} < ?", $"NOT ({r.Reading} >= ?)" }.Select(p => $"SELECT c.\"id\" FROM {r.Container} AS c WHERE {p}")),
                .. new[] { $"UPPER({j}) = ?", $"{j} || 'x' = ?", $"CHAR_LENGTH({j}) = ?", $"{j} LIKE '5%'" }.Select(p => $"SELECT c.\"id\" FROM bounded AS c WHERE {p}"),
                $"SELECT c.\"id\" FROM ordering AS c WHERE UPPER({b}) = 'TRUE'",
            ];
            var tally = Parameterised(sql);
            TestContext.Current.TestOutputHelper?.WriteLine(tally.ToString());

            tally.Judged.Should().BeGreaterThan(0, "each statement is judged over documents");
            tally.Unplanned.Concat(tally.Unasked).Concat(tally.Uncompiled).Should().BeEmpty("every statement is planned, asked of S and compiled by Calcite alone");
            tally.Witnesses.Should().BeEmpty();
            tally.Parted.Should().BeEmpty("the model reads the reading as Calcite's cast writes it");
        }

        /// <summary>
        /// Line 35 holds the bind to what the plan promised: a value no target can be sent is a failure counted apart only in
        /// a slot no fallback entry and no anchored comparison of the plan names. Planted, the reader is handed each statement
        /// with the entries whose conjunct is a disjunction taken out, so the bind refuses those slots by name where the plan
        /// answers: the keyset seek's, <c>t IN (?, 'apple')</c>'s and <c>t = ? OR s = 'a'</c>'s, each entry carrying a
        /// recheck. As built, line 35 finds nothing over them; planted, each lone surrogate such a slot holds is a witness.
        /// </summary>
        [Fact]
        public void AFailureByNameOnASlotThePlanCanDoWithoutIsAWitness()
        {
            const string S = "JSON_VALUE(c.\"DOC\", '$.s')";
            const string T = "JSON_VALUE(c.\"DOC\", '$.t')";
            string[] sql = [$"SELECT c.\"id\" FROM ordering AS c WHERE {S} > ? OR ({S} = ? AND c.\"id\" > ?)", $"SELECT c.\"id\" FROM ordering AS c WHERE {T} IN (?, 'apple')",
                $"SELECT c.\"id\" FROM ordering AS c WHERE {T} = ? OR {S} = 'a'"];
            var built = Parameterised(sql);
            var planted = Parameterised(sql, issued: query => query with { Fallbacks = [.. (query.Fallbacks ?? []).Where(f => f.Text.Contains(" OR ", StringComparison.Ordinal) == false)] });
            TestContext.Current.TestOutputHelper?.WriteLine($"as built: {built}\nplanted: {planted}\n  " + string.Join("\n  ", planted.Witnesses.Take(5)));

            (built.Witnesses.Count, built.FellBack > 0).Should().Be((0, true), "as built, a lone surrogate in such a slot is answered through the fallback");
            planted.Witnesses.Should().Contain(w => w.Contains("failed (Parameter", StringComparison.Ordinal) && (w.Contains("\\uD83D'", StringComparison.Ordinal) || w.Contains("'\\uDE00'", StringComparison.Ordinal)),
                "planted, the bind's refusal of a slot the plan can do without is a witness");
        }

        /// <summary>
        /// Line 35 reads what the reader returns as a document each time it is returned, Calcite's rows being a set of
        /// documents: as built no document is returned twice, and with each row the reader returns returned again, every
        /// document kept is a witness.
        /// </summary>
        [Fact]
        public void ADocumentTheReaderReturnsTwiceIsAWitness()
        {
            string[] sql = ["SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR (JSON_VALUE(c.\"DOC\", '$.s') = ? AND c.\"id\" > ?)"];
            Parameterised(sql).Witnesses.Should().BeEmpty("as built no document is returned twice");
            Parameterised(sql, returned: rows => rows.Concat(rows)).Witnesses.Should().Contain(w => w.Contains(" 2 times", StringComparison.Ordinal),
                "a document returned twice is not Calcite's row");
        }

        /// <summary>
        /// Line 35 judges a statement holding a parameter of a type S places no comparison of beside one it places: the
        /// <c>DECIMAL</c> or <c>REAL</c> parameter, bound in no value slot, is bound to null and to numbers, which Calcite's
        /// filter above alone reads, and the other conjunct's forms are judged through the reader. As built nothing is found;
        /// with the reader's M40 planted, the anchored ordering beside the <c>DECIMAL</c> equality is found at a lone
        /// surrogate.
        /// </summary>
        [Fact]
        public void AStatementHoldingAParameterOfATypeSPlacesNoComparisonOfIsJudged()
        {
            string[] sql = ["SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.k' RETURNING DECIMAL) = ? AND JSON_VALUE(c.\"DOC\", '$.s') > ?",
                "SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING REAL) < ? OR JSON_VALUE(c.\"DOC\", '$.name') = ?"];
            var built = Parameterised(sql);
            ParameterTally planted;
            using (RenderingPrinterFaults.Plant(RenderingPrinterFault.M40))
                planted = Parameterised(sql, targets: [CosmosServiceTarget.Azure]);
            TestContext.Current.TestOutputHelper?.WriteLine($"as built: {built}\nM40: {planted}\n  " + string.Join("\n  ", planted.Witnesses.Take(3)));

            (built.Declined, built.Sent, built.Judged > 0, built.Witnesses.Count, built.Parted.Count).Should().Be((4, 4, true, 0, 0), "each is sent and judged, and nothing is found as built");
            planted.Witnesses.Should().Contain(w => w.Contains("RETURNING DECIMAL", StringComparison.Ordinal) && (w.Contains("\\uD83D'", StringComparison.Ordinal) || w.Contains("'\\uDE00'", StringComparison.Ordinal)),
                "M40: the ordering beside the DECIMAL equality is judged");
        }

        /// <summary>
        /// A text inequality with a parameter over a property no declaration types (3B; the census's p04) sends its string
        /// branch, which the filter beneath reads as a conjunct of its own and proves, the value's slot named in it, while
        /// Calcite's own filter above holds the inequality. Planned as a plan plans it, under both sets, and run through the
        /// real reader over the documents line 35 draws, bound to every witness of a character parameter, the statement the
        /// plan built keeps every document Calcite keeps, so the plan answers as Calcite answers; and a lone surrogate, which
        /// no target can be sent, sends the branch as <c>true</c> and is rechecked in process rather than failing by name.
        /// </summary>
        [Fact]
        public void AnInequalitysStringBranchAgainstAParameterAnswersAsCalciteDoes() =>
            StringBranchAnswersAsCalciteDoes(() => new CosmosContainerMetadata("undeclared", ["/k"]), _ => true, "<>",
                _ => "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (NOT IS_NULL(@p1) AND (c.type != @p0))))");

        /// <summary>
        /// An ordering with a text parameter over a property that may hold a number, whose declaration keeps its strings below
        /// U+D800 (a <c>pattern</c> here), sends its string branch on Azure, where the service's code point order is Calcite's
        /// UTF-16 order against every value, and the property's presence under the emulator's set, whose stored order moves
        /// U+0000, which the value may hold. Planned and run as the inequality is, over the documents the declaration allows,
        /// the statement keeps every document Calcite keeps under both sets, and on Azure a lone surrogate sends the branch as
        /// <c>true</c> and is rechecked in process.
        /// </summary>
        [Theory]
        [InlineData("<")]
        [InlineData("<=")]
        [InlineData(">")]
        [InlineData(">=")]
        public void AnOrderingsStringBranchAgainstAParameterAnswersAsCalciteDoes(string op) =>
            StringBranchAnswersAsCalciteDoes(() => new CosmosContainerMetadata("ascii", ["/k"]).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(
                    """{ "type": "object", "properties": { "type": { "type": ["string", "number"], "pattern": "^[A-Za-z0-9 ]*$" } } }""")!)),
                value => value is null or J.Num || value is J.Str s && Regex.IsMatch(s.Value, "^[A-Za-z0-9 ]*$"), op,
                target => target == CosmosServiceTarget.Azure ? $"(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (c.type {op} @p0)))" : "IS_DEFINED(c.type)");

        /// <summary>
        /// Plans <c>JSON_VALUE(c."DOC", '$.type') op ?</c> over the container as a plan plans it under both sets, holds the
        /// statement to the condition each sends, and runs it through the real reader over the documents the declaration
        /// allows, bound to every witness of a character parameter: every document Calcite keeps is kept, and where the string
        /// branch is sent its fallback entry carries a recheck and a lone surrogate sends it as <c>true</c>.
        /// </summary>
        /// <param name="container">The container, made afresh for each set's reasoning.</param>
        /// <param name="allows">Whether the declaration allows a document's <c>type</c> to hold a value, absent among them.</param>
        /// <param name="op">The comparison.</param>
        /// <param name="sent">The condition each set sends.</param>
        static void StringBranchAnswersAsCalciteDoes(Func<CosmosContainerMetadata> container, Func<J?, bool> allows, string op, Func<CosmosServiceTarget, string> sent)
        {
            var type = SqlValue.Spell(JsonDocumentPath.Root.Property("type"));
            var documents = DocumentValues.Where(allows).Select((value, k) =>
            {
                var document = RenderingDocumentSampler.Document([type], [value]);
                document.Properties[Row] = new J.Num(k);
                return document;
            }).ToList();

            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                var set = CosmosRendering.SetFor(target);
                var probe = new Opened();
                var reasoning = new CosmosReasoning(new JsonFactGenerations(CosmosReasoning.Rows), new RenderingOracle(RenderingCheckRun.Measured, remembered: 1 << 10, wait: Timeout.InfiniteTimeSpan), probe);
                var metadata = container();
                var bound = RenderingInputs.Built([metadata.WithReasoning(reasoning).WithServiceTarget(target)]);
                var plan = RenderingInputs.Differential("string branch", [$"SELECT c.\"id\" FROM {metadata.Name} AS c WHERE JSON_VALUE(c.\"DOC\", '$.type') {op} ?"], bound).Single().Plan();
                var cosmos = Cosmos(plan) ?? throw new InvalidOperationException("the plan reads the container");
                var query = Adapter.Rel.Convert.CosmosConverters.GenerateQuery(cosmos, cosmos.getCluster().getRexBuilder()).Query;

                var where = sent(target);
                var branch = where.Contains("@p0", StringComparison.Ordinal);
                org.apache.calcite.plan.RelOptUtil.toString(plan).Split('\n')[0].Should().Contain("$condition=").And.Contain(op + "(", $"Calcite's own filter above holds the comparison under {set}");
                query.Sql.Should().EndWith("WHERE " + where, $"what the comparison implies is sent under {set}");
                if (branch)
                {
                    var entry = query.Fallbacks.Should().ContainSingle(f => f.Slots.SequenceEqual(new[] { "@p0" }) && f.Recheck != null,
                        "the filter beneath admitted the branch, and rechecks it where its value cannot be sent").Which;
                    entry.Text.Should().Contain($"c.type {(op == "<>" ? "!=" : op)} @p0", "the entry is the branch's");
                    where.Should().Contain(entry.Text, "and names its text in the condition sent");
                }
                else
                    query.Fallbacks.Should().BeNullOrEmpty($"presence names no slot under {set}");

                var statement = probe.Statements.First(s => s.Statement.Conjuncts is [SqlPredicate.Compare { Right: SqlValue.Parameter }]);
                var (fields, readings) = statement.BindingForCheck;
                var calcite = CalciteInProcess.Bound(statement.Conjuncts[0], fields, readings) ?? throw new InvalidOperationException("Calcite compiles the comparison");
                var (kept, fellBack) = (0, 0);
                foreach (var witness in TextWitnesses)
                {
                    var named = new Dictionary<string, object?>(StringComparer.Ordinal) { ["?0"] = witness };
                    var model = new ServiceModel(documents, ProbeRows.Measured.Serves[set].Single(), query, new Dictionary<string, SqlValue.Call>(StringComparer.Ordinal));
                    var rows = new HashSet<int>();
                    using (var cursor = CosmosCursors.Open(model, new Bound(named), query, row => row.GetProperty(Row).GetInt32()))
                        while (cursor.Read())
                            rows.Add(cursor.Current);

                    model.Problems.Should().BeEmpty(Shown(witness));
                    var replaced = branch && witness is not null && CosmosEncodable.Unencodable(witness) is not null;
                    model.Statements.Any(s => s.Contains(" " + RenderingPrinter.Replacement, StringComparison.Ordinal)).Should().Be(replaced, $"{Shown(witness)} under {set}");
                    fellBack += replaced ? 1 : 0;
                    for (var k = 0; k < documents.Count; k++)
                        if (calcite(documents[k], named) == Truths.True)
                        {
                            rows.Should().Contain(k, $"{Shown(witness)} under {set}: Calcite keeps {Documents.Json(documents[k])}");
                            kept++;
                        }
                }

                (kept > 0, fellBack > 0).Should().Be((true, branch), $"Calcite keeps documents, and where the branch is sent the witnesses holding a lone surrogate are sent it as true, under {set}");
            }

            static org.apache.calcite.rel.RelNode? Cosmos(org.apache.calcite.rel.RelNode node) => node is Adapter.Rel.CosmosRel ? node
                : Enumerable.Range(0, node.getInputs().size()).Select(i => Cosmos((org.apache.calcite.rel.RelNode)node.getInputs().get(i))).FirstOrDefault(n => n is not null);
        }

        /// <summary>
        /// A container of line 35's own, declaring a number <c>x</c> and an integer <c>i</c> within ±2^53, and an integer
        /// <c>j</c> within ±100: a path over which S proves a <c>DOUBLE</c>, a <c>FLOAT</c> and a <c>BIGINT</c> comparison
        /// with a parameter, and a <c>TINYINT</c> and a <c>SMALLINT</c> one within its type, which no declaration of the
        /// differential's containers holds.
        /// </summary>
        static readonly CosmosContainerMetadata Bounded = new CosmosContainerMetadata("bounded", ["/category"]).WithFacts(CosmosSchemaRecognition.ReadFrom(JsonNode.Parse(
            """
            { "type": "object", "properties": {
                "x": { "type": "number", "minimum": -9007199254740992, "maximum": 9007199254740992 },
                "i": { "type": "integer", "minimum": -9007199254740992, "maximum": 9007199254740992 },
                "j": { "type": "integer", "minimum": -100, "maximum": 100 } } }
            """)!));

        /// <summary>The containers line 35 plans over: the differential's, and <see cref="Bounded"/>.</summary>
        internal static IReadOnlyList<CosmosContainerMetadata> ParameterContainers => [.. CosmosDifferentialTests.Containers, Bounded];

        /// <summary>The readings line 35 generates, each over the container whose declaration it reads, by what the declaration says of the path.</summary>
        static readonly (string Container, string Reading)[] Readings =
        [
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.s')"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.t')"),
            ("products", "JSON_VALUE(c.\"DOC\", '$.name')"),
            ("strings", "JSON_VALUE(c.\"DOC\", '$.a')"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.s' RETURNING VARCHAR(1))"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.s' RETURNING CHAR(3))"),
            ("ordering", "c.\"id\""),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER)"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.k' RETURNING TINYINT)"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.k' RETURNING SMALLINT)"),
            ("declared", "JSON_VALUE(c.\"DOC\", '$.v' RETURNING BIGINT)"),
            ("products", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING BIGINT)"),
            ("declared", "JSON_VALUE(c.\"DOC\", '$.v' RETURNING DOUBLE)"),
            ("products", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING DOUBLE)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING DOUBLE)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING FLOAT)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.x' RETURNING BIGINT)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.i' RETURNING DOUBLE)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.i' RETURNING FLOAT)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.i' RETURNING BIGINT)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.j' RETURNING TINYINT)"),
            ("bounded", "JSON_VALUE(c.\"DOC\", '$.j' RETURNING SMALLINT)"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN)"),
            ("ordering", "CAST(JSON_VALUE(c.\"DOC\", '$.k') AS INTEGER)"),
            ("bounded", "CAST(JSON_VALUE(c.\"DOC\", '$.i') AS BIGINT)"),
            ("ordering", "CAST(JSON_VALUE(c.\"DOC\", '$.b') AS BOOLEAN)"),
            ("products", "c.\"_ts\""),
            ("products", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL)"),
            ("products", "JSON_VALUE(c.\"DOC\", '$.price' RETURNING REAL)"),
            ("ordering", "JSON_VALUE(c.\"DOC\", '$.s') || 'x'"),
            ("strings", "UPPER(JSON_VALUE(c.\"DOC\", '$.a'))"),
            ("strings", "LOWER(JSON_VALUE(c.\"DOC\", '$.a'))"),
            ("strings", "CHAR_LENGTH(JSON_VALUE(c.\"DOC\", '$.b'))"),
            ("strings", "SUBSTRING(JSON_VALUE(c.\"DOC\", '$.b') FROM 1 FOR 2)"),
            ("strings", "TRIM(JSON_VALUE(c.\"DOC\", '$.w'))"),
        ];

        static readonly string[] Operators = ["=", "<>", "<", "<=", ">", ">="];

        /// <summary>The generated population: each reading compared with a parameter by each operator, at <c>Pos</c> and beneath a <c>NOT</c>.</summary>
        internal static IReadOnlyList<string> GeneratedParameterStatements =>
            [.. Readings.SelectMany(r => Operators.SelectMany(op => new[] { $"{r.Reading} {op} ?", $"NOT ({r.Reading} {op} ?)" }
                .Select(p => $"SELECT c.\"id\" FROM {r.Container} AS c WHERE {p}")))];

        /// <summary>
        /// Orderings against a character parameter that stand beneath <c>AND</c> and <c>OR</c> alone beside one beneath a
        /// <c>NOT</c> or in a <c>CASE</c>: the first read over its anchor place, the other over its parameter's own.
        /// </summary>
        static readonly string[] AnchoredBesideStatements =
        [
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR NOT (JSON_VALUE(c.\"DOC\", '$.a') >= ?)",
            "SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR NOT (c.\"_etag\" >= ?)",
            "SELECT c.\"id\" FROM ordering AS c WHERE JSON_VALUE(c.\"DOC\", '$.t') <= ? OR NOT (c.\"_etag\" < ?)",
            "SELECT c.\"id\" FROM ordering AS c WHERE (JSON_VALUE(c.\"DOC\", '$.s') > ? AND NOT (c.\"_etag\" >= ?)) OR JSON_VALUE(c.\"DOC\", '$.k' RETURNING INTEGER) = ?",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') >= ? OR CASE WHEN JSON_VALUE(c.\"DOC\", '$.a') > ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR NOT (JSON_VALUE(c.\"DOC\", '$.s') >= ?)",
        ];

        /// <summary>
        /// Text comparisons with a parameter that <c>AND</c> and <c>OR</c> alone lead to, beside one beneath a <c>NOT</c>,
        /// beneath a truth test but <c>IS TRUE</c> or in a <c>CASE</c>, and beside a <c>NOT</c> over a literal: a lone
        /// surrogate bound to one that stands is sent through the fallback, the other answered in its recheck.
        /// </summary>
        static readonly string[] AnsweredBesideStatements =
        [
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.a') = ? OR NOT (JSON_VALUE(c.\"DOC\", '$.w') = ?)",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.s') > ? OR JSON_VALUE(c.\"DOC\", '$.a') = ? OR NOT (JSON_VALUE(c.\"DOC\", '$.w') = ?)",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.a') = ? OR (JSON_VALUE(c.\"DOC\", '$.w') = ?) IS NOT TRUE",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.a') = ? OR CASE WHEN JSON_VALUE(c.\"DOC\", '$.w') = ? THEN c.\"id\" = 'b' ELSE c.\"id\" = 'a' END",
            "SELECT c.\"id\" FROM strings AS c WHERE JSON_VALUE(c.\"DOC\", '$.a') = ? OR NOT (JSON_VALUE(c.\"DOC\", '$.w') = 'x')",
        ];

        /// <summary>
        /// Text inequalities with a parameter over a property that may hold a number, beside an admitted equality and alone:
        /// each weakens to its string branch (3B), which names the value's slot, sent as <c>true</c> where the value cannot be.
        /// </summary>
        static readonly string[] WeakenedStatements =
        [
            RenderingInputs.ParameterisedSql,
            "SELECT c.\"id\" FROM typed AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') <> ?",
        ];

        /// <summary>
        /// Line 35's population: the differential's statements with parameters, held permanently, the generated ones, the
        /// orderings anchored beside one that is not, the comparisons answered beside one that is not, and the inequalities
        /// weakened to their string branch.
        /// </summary>
        internal static IReadOnlyList<string> ParameterPopulation =>
            [.. CosmosDifferentialTests.ParameterisedStatements.Concat(GeneratedParameterStatements).Concat(AnchoredBesideStatements).Concat(AnsweredBesideStatements)
                .Concat(WeakenedStatements).Distinct()];

        /// <summary>The witnesses of a character parameter (spec §10.2): a lone high and a lone low surrogate among them, and <c>a</c> with one, against a stored <c>a</c> U+FFFD.</summary>
        internal static readonly string?[] TextWitnesses = [null, "", "x", "\0", "﷐", "�", "", "\U0001F600", "30", "\uD83D", "\uDE00", "a\uD83D", "a"];

        /// <summary>The witnesses of an integer parameter: each type's limits, 0, ±1, ±2^31, ±2^53 and ±(2^53 + 1).</summary>
        internal static readonly long?[] IntegerWitnesses = [null, 0, 1, -1, 127, -128, 255, 32767, -32768, 2147483647, -2147483648, 2147483648, -2147483649, 9007199254740992, -9007199254740992,
            9007199254740993, -9007199254740993, long.MaxValue, long.MinValue];

        /// <summary>The witnesses of an approximate parameter: 0, −0.0, 1.5, 0.1 and 2^53, against a stored 2^53 + 1 among the documents.</summary>
        internal static readonly double?[] DoubleWitnesses = [null, 0d, -0d, 1.5, 0.1, 9007199254740992d];

        internal static readonly bool?[] BooleanWitnesses = [null, true, false];

        /// <summary>
        /// The values a document's path takes: each class, strings at every band (a pair, U+FFFD, U+E000, U+0000, U+FDD0, and
        /// <c>a</c> U+FFFD, what a lone surrogate is stored as), numbers at the boundaries the witnesses lie at and 2^53 + 1
        /// written with a point, which Azure holds as an integer, a null, an object, an array, and absent.
        /// </summary>
        static readonly J?[] DocumentValues =
        [
            null, new J.Null(), new J.Bool(true), new J.Bool(false),
            new J.Str(""), new J.Str("x"), new J.Str("\0"), new J.Str("\0a"), new J.Str("﷐"), new J.Str("�"), new J.Str(""), new J.Str("😀"),
            new J.Str("30"), new J.Str("a"), new J.Str("a�"), new J.Str("a"), new J.Str("ab"), new J.Str("b"), new J.Str("x  "),
            new J.Num(0m), new J.Num(1m), new J.Num(-1m), new J.Num(30m), new J.Num(127m), new J.Num(255m), new J.Num(2147483647m), new J.Num(2147483648m), new J.Num(-2147483649m),
            new J.Num(9007199254740992m), new J.Num(9007199254740992.0m), new J.Num(9007199254740993m), new J.Num(9007199254740993.0m), new J.Num(-9007199254740993m), new J.Num(9223372036854775807m),
            new J.Num(-9223372036854775808m), new J.Num(1.5m), new J.Num(0.1m),
            new J.Obj(new(StringComparer.Ordinal)), new J.Arr([]),
        ];

        /// <summary>How many documents a statement is judged over at most: past it, each path's values are cycled rather than crossed.</summary>
        const int MostDocuments = 2048;

        /// <summary>How many bindings a statement of several parameters is judged under at most: past it, each parameter's witnesses are taken beside fixed values of the others.</summary>
        const int MostBindings = 400;

        /// <summary>
        /// Line 35 over statements: each planned in a schema of its own asking a graph, the registry's unless a plant gives
        /// one, under each target's set, over <see cref="ParameterContainers"/> unless others are given, its admission taken
        /// with every conjunct S's, and judged as <see cref="NoParameterFormHasAWitness"/> judges it; a plant may change what
        /// the printer is told each anchor place holds (G21), the statement the reader is handed in place of the one the plan
        /// built, which line 35 still judges by the plan's own, or the rows the reader returns.
        /// </summary>
        internal static ParameterTally Parameterised(IReadOnlyList<string> sql, RenderingGraph? graph = null,
            Func<IReadOnlyDictionary<long, ValueSet<string>>?, IReadOnlyDictionary<long, ValueSet<string>>?>? anchors = null, IReadOnlyList<CosmosServiceTarget>? targets = null,
            IReadOnlyList<CosmosContainerMetadata>? containers = null, Func<CosmosQuery, CosmosQuery>? issued = null, Func<IReadOnlyList<int>, IEnumerable<int>>? returned = null)
        {
            var tally = new ParameterTally();
            foreach (var target in targets ?? [CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator])
            {
                var set = CosmosRendering.SetFor(target);
                foreach (var text in sql.Distinct())
                {
                    // A schema of the statement's own, so that S opens a bundle for it: a question is keyed by its parameters'
                    // types, never their lengths, and one asked before would be answered from S's memo unseen.
                    var probe = new Opened();
                    var oracle = new RenderingOracle(graph ?? RenderingCheckRun.Measured, remembered: 1 << 10, wait: Timeout.InfiniteTimeSpan);
                    var reasoning = new CosmosReasoning(new JsonFactGenerations(CosmosReasoning.Rows), oracle, probe);
                    var bound = RenderingInputs.Built([.. (containers ?? ParameterContainers).Select(c => c.WithReasoning(reasoning).WithServiceTarget(target))]);
                    tally.Statements++;
                    try
                    {
                        RenderingInputs.Differential("line 35", [text], bound).Single().Plan();
                    }
                    catch (Exception e) when (e is not Xunit.Sdk.XunitException)
                    {
                        tally.Unplanned.Add($"{set} {text}: {e.GetType().Name}: {e.Message}");
                        continue;
                    }

                    if ((probe.Statements.FirstOrDefault(s => s.Conjuncts.Any(c => CosmosParameterSlots.In(c).Count > 0)) ?? probe.Statements.FirstOrDefault()) is not { } statement)
                    {
                        tally.Unasked.Add($"{set} {text}");
                        continue;
                    }

                    Judge(tally, text, statement, set, probe, anchors, issued, returned);
                    GC.KeepAlive(bound);
                }
            }

            return tally;
        }

        /// <summary>
        /// One statement under a set: its admission with every conjunct S's, its forms and its residuals' weakenings printed
        /// and built into a statement as a plan builds one, and each binding of its parameters run through the reader over
        /// the documents, beside Calcite in process and <see cref="IrEval"/>.
        /// </summary>
        static void Judge(ParameterTally tally, string text, CosmosFilterStatement statement, RenderingSet set, Opened probe,
            Func<IReadOnlyDictionary<long, ValueSet<string>>?, IReadOnlyDictionary<long, ValueSet<string>>?>? anchors, Func<CosmosQuery, CosmosQuery>? issued,
            Func<IReadOnlyList<int>, IEnumerable<int>>? returned)
        {
            var conjuncts = statement.Statement.Conjuncts;
            var rendering = new CosmosFilterRendering(statement, set, probe, [.. conjuncts.Select(_ => true)], null);
            CosmosStatementScope? scope = null;
            scope = CosmosOracle.For(statement.DeclarationForCheck).Admit(statement.Statement, round => new([], rendering.Answer(round, scope!)));
            _ = scope.Residual;
            var resolution = rendering.Resolve(scope);
            var held = anchors is null ? resolution.Anchors : anchors(resolution.Anchors);
            var target = ProbeRows.Measured.Serves[set].Single();
            var where = $"{set} {text}";

            // The statement a plan sends: each admitted conjunct's form, and each residual's weakening the printer writes.
            var implementor = new CosmosImplementor(statement.RexBuilderForCheck, TestReasoning.Bind(new CosmosContainerMetadata("line35")).WithServiceTarget(ServiceTargetOf(set)));
            implementor.Query.SelectProperty(Row, "c." + Row);
            var (printed, residual, handed) = (new List<string>(), new List<int>(), new List<RenderingPrinterTests.ParameterForm>());
            var stored = CosmosRendering.StoresSpelled(ServiceTargetOf(set));
            for (var i = 0; i < conjuncts.Count; i++)
            {
                if (resolution.Voided == false && resolution.Forms.TryGetValue(i, out var form))
                {
                    printed.Add(statement.Print(i, form, implementor.Parameters, resolution.Spellings, held));
                    handed.Add(RenderingPrinterTests.FormOf($"{where}, conjunct {i}", statement, i, form, resolution.Spellings, held, stored, weakening: false));
                    continue;
                }

                residual.Add(i);
                if (resolution.Weakenings.TryGetValue(i, out var weakening) && statement.Prints(i, weakening, resolution.Spellings, weakening: true))
                {
                    printed.Add(statement.Print(i, weakening, implementor.Parameters, resolution.Spellings, weakening: true));
                    handed.Add(RenderingPrinterTests.FormOf($"{where}, conjunct {i}", statement, i, weakening, resolution.Spellings, null, stored, weakening: true));
                }
            }

            // The printer's whole output for each form it was handed, held to what the form implies (the grown round trip):
            // the records the failure branch below reads a promise off are held over the line's own forms.
            foreach (var form in handed)
            {
                tally.RoundTrips++;
                if (RenderingPrinterTests.Recorded(form) is { } wrong)
                    tally.Witnesses.Add(wrong);
            }

            var slots = statement.Conjuncts.SelectMany(c => CosmosParameterSlots.In(c)).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value);
            var bound = implementor.Parameters.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().ToList();

            // A parameter of a type S places no comparison of is bound in no value slot of a form S sends (spec §10.2: DECIMAL
            // and REAL decline); the statement is judged with it bound only where Calcite's filter above reads it.
            var unplaced = slots.Where(s => WitnessesOf(s.Value) is null).Select(s => s.Key).ToHashSet();
            if (unplaced.Count > 0)
            {
                tally.Declined++;
                var named = bound.Where(v => unplaced.Contains(v.Ordinal) && v.Presence == false).ToList();
                foreach (var value in named)
                    tally.Witnesses.Add($"{where}: a slot of ?{value.Ordinal}, of type {value.TypeName?.getName()}, which S places no comparison of, is bound in {string.Join(" AND ", printed)}");
                if (named.Count > 0)
                    return;
            }

            if (printed.Count == 0)
            {
                tally.Unsent++;
                return;
            }

            tally.Sent++;
            tally.Forms.Add($"{where}: {(residual.Count == 0 ? "admitted" : "weakened")} {string.Join(" AND ", printed)}");
            implementor.Query.Where = printed.Count == 1 ? printed[0] : "(" + string.Join(" AND ", printed) + ")";
            var query = implementor.Build();
            var sent = string.Join(" AND ", printed);

            // The slots the plan can do without, by name: each value slot a fallback entry names, and each anchored
            // comparison's (spec §3.6). A value no target can be sent fails by name only in another.
            var droppable = (query.Fallbacks ?? []).SelectMany(f => f.Slots)
                .Concat((query.Order?.Comparisons ?? []).Where(c => c.Outside != JsonCharacterBand.None).Select(c => c.Parameter)).ToHashSet(StringComparer.Ordinal);
            var valueSlots = query.Parameters.Where(p => p.Value is CosmosDynamicValue { Presence: false, Bound: CosmosAnchorBound.None, RowCount: null }).ToList();

            var (fields, readings) = statement.BindingForCheck;
            var calcite = statement.Conjuncts.Select(c => CalciteInProcess.Bound(c, fields, readings)).ToList();
            if (calcite.Any(c => c is null))
            {
                tally.Uncompiled.Add(where);
                return;
            }

            var documents = DocumentsOf(statement, probe);
            var computed = conjuncts.SelectMany(c => c.Computed).Where(c => c.Spelled is not null).DistinctBy(c => c.Spelled).ToDictionary(c => c.Spelled!, StringComparer.Ordinal);
            var model = new ServiceModel(documents, target, query, computed);
            foreach (var binding in Bindings(slots, probe))
            {
                tally.Bindings++;
                var named = binding.ToDictionary(b => "?" + b.Key.ToString(CultureInfo.InvariantCulture), b => b.Value);
                var shown = string.Join(", ", binding.OrderBy(b => b.Key).Select(b => $"?{b.Key}={Shown(b.Value)}"));
                var world = WorldOf(binding, slots);

                // Calcite's truths of each conjunct on each document, the parameters bound as its own driver binds them.
                var truths = documents.Select(d => calcite.Select(c => c!(d, named)).ToList()).ToList();
                var raises = truths.Any(t => t.Contains(Truths.Raises));

                // What the reader returns, a document counted each time it is returned: Calcite's rows are a set of documents,
                // so a document returned twice is a witness.
                Dictionary<int, int>? kept = null;
                string? failure = null;
                model.Reset();
                try
                {
                    using var cursor = CosmosCursors.Open(model, new Bound(named), issued?.Invoke(query) ?? query, row => row.GetProperty(Row).GetInt32());
                    var rows = new List<int>();
                    while (cursor.Read())
                        rows.Add(cursor.Current);

                    kept = [];
                    foreach (var k in returned?.Invoke(rows) ?? rows)
                        kept[k] = kept.GetValueOrDefault(k) + 1;
                }
                catch (Exception e) when (e is CosmosExecutionException or CosmosTranslationException)
                {
                    failure = e.Message;
                }

                tally.Witnesses.AddRange(model.Problems.Select(p => $"{where}, bound {shown}: {p}"));
                if (failure is not null)
                {
                    // A value no target can be sent, once its type has cut it, held in a value slot the plan cannot do without:
                    // the failure the plan leaves, beneath a NOT or in a CASE. Where the plan can do without every slot holding
                    // one, it promised an answer, and the bind's refusal is a witness whatever Calcite raises on.
                    var unsendable = binding.Where(b => b.Value is string s && CosmosEncodable.Unencodable(slots[b.Key].Length is int n && s.Length > n ? s[..n] : s) is not null)
                        .Select(b => b.Key).ToHashSet();
                    var promised = valueSlots.Where(p => unsendable.Contains(((CosmosDynamicValue)p.Value!).Ordinal)).All(p => droppable.Contains(p.Name));
                    if (unsendable.Count > 0 && promised == false)
                        tally.FailedByName++;
                    else if (raises && (unsendable.Count == 0 || failure.Contains("lone surrogate", StringComparison.Ordinal) == false))
                        tally.FailsAsCalcite++;
                    else
                        tally.Witnesses.Add($"{where}, bound {shown}: sent {sent}, failed ({failure}) where "
                            + (unsendable.Count > 0 ? "the plan can do without every slot holding a value no target can be sent" : "Calcite answers every document"));
                    continue;
                }

                foreach (var (k, times) in kept!.Where(k => k.Value > 1))
                    tally.Witnesses.Add($"{where}, bound {shown}: sent {sent} ({string.Join(" | ", model.Statements.Distinct())}), returned {Documents.Json(documents[k])} {times} times");

                if (model.Statements.Any(s => s != query.Sql))
                    tally.Reissued++;
                if (model.Statements.Any(s => s.Contains(" " + RenderingPrinter.Replacement, StringComparison.Ordinal) && query.Sql.Contains(" " + RenderingPrinter.Replacement, StringComparison.Ordinal) == false))
                    tally.FellBack++;

                for (var k = 0; k < documents.Count; k++)
                {
                    var t = truths[k];
                    if (t.Any(x => x is null))
                        continue;

                    if (t.Contains(Truths.Raises))
                    {
                        tally.Raised++;
                        continue;
                    }

                    if (model.Unmeasured.Contains(k))
                    {
                        tally.Unmeasured++;
                        tally.UnmeasuredBy[where] = tally.UnmeasuredBy.GetValueOrDefault(where) + 1;
                        continue;
                    }

                    tally.Judged++;
                    for (var i = 0; i < conjuncts.Count; i++)
                        if (Model(conjuncts[i], documents[k], world) is { Count: > 0 } modelled && modelled.Contains(t[i]!.Value) == false)
                            tally.Parted.Add($"{where}, bound {shown}, on {Documents.Json(documents[k])}: Calcite {t[i]} where IrEval says {string.Join("|", modelled)} of {conjuncts[i]}");

                    var calciteKeeps = t.All(x => x == Truths.True);
                    var serviceKeeps = kept.ContainsKey(k) && residual.All(i => t[i] == Truths.True);
                    if (calciteKeeps == serviceKeeps)
                    {
                        tally.Agreed++;
                        continue;
                    }

                    tally.Witnesses.Add($"{where}, bound {shown}: sent {sent} ({string.Join(" | ", model.Statements.Distinct())}), on {Documents.Json(documents[k])}: "
                        + $"Calcite {string.Join(" ", t)}, kept {serviceKeeps}");
                }
            }

            GC.KeepAlive(scope);
        }

        /// <summary>A target's set's service target, which the statement the reader is handed is built for.</summary>
        static CosmosServiceTarget ServiceTargetOf(RenderingSet set) => set == RenderingSet.Emulator ? CosmosServiceTarget.Emulator : CosmosServiceTarget.Azure;

        /// <summary>
        /// IrEval's truths of a conjunct on a document under a world binding its parameters, every mode, its raises left out;
        /// none where a mode tossed a coin or is not modelled.
        /// </summary>
        static List<Truths>? Model(SqlPredicate conjunct, J.Obj document, World? world) => world is null ? null : Tally.Calcite(conjunct, document, world);

        /// <summary>
        /// The world IrEval reads a binding in: each parameter the value Calcite's runtime converts it to (#267's conversion, held to
        /// Calcite's generated code by <c>CosmosQueriesTests</c>); none where a value does not convert, where Calcite raises.
        /// </summary>
        static World? WorldOf(IReadOnlyDictionary<long, object?> binding, IReadOnlyDictionary<long, CosmosDynamicValue> slots)
        {
            var bound = new Dictionary<long, SqlDatum>();
            foreach (var (ordinal, value) in binding)
            {
                object? converted;
                try
                {
                    converted = CosmosQueries.Converted(value, slots[ordinal]);
                }
                catch (CosmosExecutionException)
                {
                    return null;
                }

                bound[ordinal] = converted switch
                {
                    null => SqlDatum.Null,
                    string s => new SqlDatum.Text(s),
                    java.lang.Boolean b => new SqlDatum.Boolean(b.booleanValue()),
                    java.lang.Double d => new SqlDatum.Double(d.doubleValue()),
                    java.lang.Float f => new SqlDatum.Double(f.floatValue()),
                    java.math.BigDecimal d => new SqlDatum.Exact(decimal.Parse(d.toPlainString(), CultureInfo.InvariantCulture)),
                    java.lang.Number n => new SqlDatum.Exact(n.longValue()),
                    _ => SqlDatum.Raise,
                };
            }

            return new World(35, bound);
        }

        /// <summary>The witnesses of a parameter by its type, each in the class Calcite's own driver hands a caller's value through as; none for a type S places no comparison of.</summary>
        static IReadOnlyList<object?>? WitnessesOf(CosmosDynamicValue slot) => slot.TypeName?.getName() switch
        {
            "VARCHAR" or "CHAR" => [.. TextWitnesses],
            "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" => [.. IntegerWitnesses.Select(v => v is long l ? java.lang.Long.valueOf(l) : null)],
            "DOUBLE" or "FLOAT" => [.. DoubleWitnesses.Select(v => v is double d ? java.lang.Double.valueOf(d) : null)],
            "BOOLEAN" => [.. BooleanWitnesses.Select(v => v is bool b ? java.lang.Boolean.valueOf(b) : null)],
            _ => null,
        };

        /// <summary>
        /// The values a parameter of a type S places no comparison of is bound to, which no form S sends binds and Calcite's
        /// filter above alone reads: null, and for a <c>DECIMAL</c> each integer witness and for a <c>REAL</c> each double
        /// witness, in the class Calcite's own driver hands a caller's value through as.
        /// </summary>
        static IReadOnlyList<object?> UnplacedWitnessesOf(CosmosDynamicValue slot) => slot.TypeName?.getName() switch
        {
            "DECIMAL" => [.. IntegerWitnesses.Select(v => v is long l ? java.lang.Long.valueOf(l) : null)],
            "REAL" => [.. DoubleWitnesses.Select(v => v is double d ? java.lang.Double.valueOf(d) : null)],
            _ => [null],
        };

        /// <summary>A cell's witness of a parameter as a value of its type: a string, a long, a double or a boolean, as the driver hands one; none of another class.</summary>
        static bool TryValueOf(J? witness, CosmosDynamicValue slot, out object? value)
        {
            value = null;
            var type = slot.TypeName?.getName();
            switch (witness)
            {
                case J.Null:
                    return true;
                case J.Str s when type is "VARCHAR" or "CHAR":
                    value = s.Value;
                    return true;
                case J.Num n when type is "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" && n.Value == decimal.Truncate(n.Value) && n.Value >= long.MinValue && n.Value <= long.MaxValue:
                    value = java.lang.Long.valueOf((long)n.Value);
                    return true;
                case J.Num n when type is "DOUBLE" or "FLOAT":
                    value = java.lang.Double.valueOf(double.Parse(n.Value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
                    return true;
                case J.Bool b when type == "BOOLEAN":
                    value = java.lang.Boolean.valueOf(b.Value);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The bindings a statement is judged under: each parameter through every witness of its type and every value a
        /// bundle's cell set it to, a parameter of a type S places no comparison of through <see cref="UnplacedWitnessesOf"/>. One parameter takes each; several take every combination up to <see cref="MostBindings"/>,
        /// and past it each witness of one beside the others bound alike to each value of a short list, and every parameter of
        /// one type bound to one value, as a keyset seek binds its last row's value twice.
        /// </summary>
        static IEnumerable<IReadOnlyDictionary<long, object?>> Bindings(IReadOnlyDictionary<long, CosmosDynamicValue> slots, Opened probe)
        {
            var each = slots.ToDictionary(s => s.Key, s =>
            {
                var values = (WitnessesOf(s.Value) ?? UnplacedWitnessesOf(s.Value)).ToList();
                foreach (var witness in probe.Witnesses(PlaceSpellings.Parameter(s.Key)).Concat(probe.Witnesses(PlaceSpellings.Anchor(s.Key))))
                    if (TryValueOf(witness, s.Value, out var value) && values.Any(v => Same(v, value)) == false)
                        values.Add(value);

                return values;
            });
            var ordinals = each.Keys.OrderBy(o => o).ToList();
            if (ordinals.Aggregate(1L, (n, o) => n * each[o].Count) <= MostBindings)
            {
                foreach (var combination in ordinals.Aggregate((IEnumerable<IReadOnlyList<object?>>)[[]], (all, o) => all.SelectMany(c => each[o].Select(v => (IReadOnlyList<object?>)[.. c, v]))))
                    yield return ordinals.Select((o, i) => (o, combination[i])).ToDictionary(p => p.o, p => p.Item2);

                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyDictionary<long, object?>? Once(Dictionary<long, object?> binding) =>
                seen.Add(string.Join(",", binding.OrderBy(b => b.Key).Select(b => Shown(b.Value)))) ? binding : null;

            foreach (var o in ordinals)
                foreach (var value in each[o])
                {
                    if (Once(ordinals.ToDictionary(p => p, p => slots[p].TypeName == slots[o].TypeName ? value : each[p][0])) is { } alike)
                        yield return alike;

                    foreach (var pivot in Enumerable.Range(0, Math.Min(4, ordinals.Min(p => each[p].Count))))
                        if (Once(ordinals.ToDictionary(p => p, p => p == o ? value : each[p][pivot])) is { } beside)
                            yield return beside;
                }
        }

        static bool Same(object? a, object? b) => Shown(a) == Shown(b);

        /// <summary>A value as a witness line shows it: a string's UTF-16 units, so a lone surrogate shows.</summary>
        static string Shown(object? value) => value switch
        {
            null => "null",
            string s => "'" + string.Concat(s.Select(u => u is >= ' ' and < '\u007F' ? u.ToString() : "\\u" + ((int)u).ToString("X4", CultureInfo.InvariantCulture))) + "'",
            java.lang.Double d => d.doubleValue() == 0 && double.IsNegative(d.doubleValue()) ? "-0.0" : d.doubleValue().ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "?",
        };

        /// <summary>
        /// The documents a statement is judged over: each path it reads set to each value its bundle's cells set it to and
        /// each of <see cref="DocumentValues"/>, a document's id a string as the service holds one, crossed over the paths up
        /// to <see cref="MostDocuments"/> and cycled past it; none the declaration rules out (<see cref="RuledOut(IReadOnlyList{JsonFactRule}, J.Obj, IReadOnlySet{string})"/>).
        /// Each carries its number in <see cref="Row"/>.
        /// </summary>
        static List<J.Obj> DocumentsOf(CosmosFilterStatement statement, Opened probe)
        {
            var paths = statement.Statement.Conjuncts.SelectMany(c => c.Places).Distinct().Select(SqlValue.Spell).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var rules = statement.DeclarationForCheck.Rules;
            var id = SqlValue.Spell(JsonDocumentPath.Root.Property("id"));
            var each = paths.ToDictionary(p => p, p =>
            {
                var values = DocumentValues.Concat(probe.Witnesses(p))
                    .Where(v => p != id || v is J.Str { Value.Length: > 0 })
                    .DistinctBy(v => v is null ? "absent" : Documents.Json(v)).ToList();
                return values.Where(v => RuledOut(rules, RenderingDocumentSampler.Document([p], [v]), new HashSet<string>([p], StringComparer.Ordinal)) == false).ToList();
            });

            var set = paths.ToHashSet(StringComparer.Ordinal);
            var crossed = paths.Aggregate(1L, (n, p) => n * Math.Max(1, each[p].Count)) <= MostDocuments;
            var combinations = crossed
                ? paths.Aggregate((IEnumerable<IReadOnlyList<J?>>)[[]], (all, p) => all.SelectMany(c => each[p].Select(v => (IReadOnlyList<J?>)[.. c, v]))).ToList()
                : paths.Any(p => each[p].Count == 0) ? []
                : [.. Enumerable.Range(0, paths.Max(p => each[p].Count) * paths.Count).Select(j => (IReadOnlyList<J?>)[.. paths.Select((p, i) => each[p][(j + i * (j / each[p].Count)) % each[p].Count])])];

            var documents = new List<J.Obj>();
            foreach (var values in combinations)
            {
                var document = RenderingDocumentSampler.Document(paths, values);
                if (RuledOut(rules, document, set))
                    continue;

                document.Properties[Row] = new J.Num(documents.Count);
                documents.Add(document);
            }

            return documents;
        }

        /// <summary>
        /// Whether a document is none the container holds: a rule of its declaration over the paths the document sets alone,
        /// read by the declaration's own evaluator, whose body holds of it and whose head does not (<see cref="RuledOut(RenderingMemo.Claimed, J.Obj)"/>).
        /// A pattern states the classes a string was written in, and the document holds what the service stores of it, a
        /// lone surrogate written as U+FFFD, a unit of the high band.
        /// </summary>
        static bool RuledOut(IReadOnlyList<JsonFactRule> rules, J.Obj document, IReadOnlySet<string> paths)
        {
            static Cosmos.Facts.JsonFact Stored(Cosmos.Facts.JsonFact fact) => fact.Claim is JsonClaim.Written w
                ? fact with { Claim = new JsonClaim.Characters(w.Bands | (w.Bands.HasFlag(JsonCharacterBand.Surrogates) ? JsonCharacterBand.HighBmp | JsonCharacterBand.Replacement : JsonCharacterBand.None)) }
                : fact;

            return rules.Any(rule => rule.Body.Append(rule.Head).All(f => paths.Contains(SqlValue.Spell(f.Path))
                && f.Claim is JsonClaim.Present or JsonClaim.OfType or JsonClaim.EqualTo or JsonClaim.OneOf or JsonClaim.NotEqualTo or JsonClaim.LowerBound or JsonClaim.UpperBound
                    or JsonClaim.Characters or JsonClaim.Written)
                && rule.Body.All(fact => Declaration.Holds(document, Stored(fact))) && Declaration.Holds(document, Stored(rule.Head)) == false);
        }

        /// <summary>What line 35 judged: statements, bindings and documents, each witness, and each document where the model parts from Calcite.</summary>
        internal sealed class ParameterTally
        {

            public int Statements, Declined, Unsent, Sent, Bindings, Judged, Agreed, Raised, Unmeasured, FailedByName, FailsAsCalcite, Reissued, FellBack, RoundTrips;

            public List<string> Unplanned { get; } = [];

            public List<string> Unasked { get; } = [];

            public Dictionary<string, int> UnmeasuredBy { get; } = new(StringComparer.Ordinal);

            public List<string> Uncompiled { get; } = [];

            public List<string> Witnesses { get; } = [];

            /// <summary>What each statement sent, under each set: its forms if S admitted every conjunct, or what it weakened.</summary>
            public List<string> Forms { get; } = [];

            public List<string> Parted { get; } = [];

            public override string ToString() => $"{Statements} statements and sets ({Unplanned.Count} not planned, {Unasked.Count} S was not asked of, "
                + $"{Unsent} sending nothing of S's, {Uncompiled.Count} Calcite could not compile alone; {Declined} holding a parameter of a type S places no comparison of), "
                + $"{Sent} sent, {RoundTrips} forms held to their records: {Bindings} bindings, {Judged} documents judged, {Agreed} agreed, "
                + $"{Raised} where Calcite raises, {Unmeasured} unmeasured; {FailedByName} bindings failing by name on a value no target can be sent, {FailsAsCalcite} failing where Calcite raises; "
                + $"{Reissued} bindings read again, {FellBack} through a fallback; {Witnesses.Count} witnesses, {Parted.Count} documents where IrEval parts from Calcite";

        }

        /// <summary>A data context holding the values a statement's parameters are bound to, by name, as Calcite's own driver holds them.</summary>
        sealed class Bound(IReadOnlyDictionary<string, object?> values) : org.apache.calcite.DataContext
        {

            public org.apache.calcite.schema.SchemaPlus getRootSchema() => null!;

            public org.apache.calcite.adapter.java.JavaTypeFactory getTypeFactory() => null!;

            public org.apache.calcite.linq4j.QueryProvider getQueryProvider() => null!;

            public object? get(string name) => values.TryGetValue(name, out var value) ? value : null;

        }

        /// <summary>
        /// A schema's probe that keeps each statement whose bundle S opened and the value each cell of each bundle sets each
        /// place to, the parameter's place among them (<see cref="RenderingCheckRun.Witnessed"/>), and asks no set beside the
        /// statement's own.
        /// </summary>
        sealed class Opened : ICosmosRenderingProbe
        {

            readonly ConcurrentDictionary<string, ConcurrentDictionary<string, J?>> _witnesses = new(StringComparer.Ordinal);

            public ConcurrentQueue<CosmosFilterStatement> Statements { get; } = new();

            public IReadOnlyList<RenderingSet> Sets => [];

            public Func<SqlPredicate, bool>? ReadExactly => null;

            public Func<CosmosStatementScope, int, (Scope? Context, PredicateRules? Rules)?>? RenderedFrom => null;

            public Func<string, string>? Signature => null;

            /// <summary>The values the bundles' cells set a place to, by its spelling.</summary>
            public IEnumerable<J?> Witnesses(string place) => _witnesses.TryGetValue(place, out var values) ? values.Values : [];

            void ICosmosRenderingProbe.Opened(CosmosFilterStatement statement, CosmosFilterRendering.Question question, RenderingBundle bundle, IReadOnlyList<Pred> terms,
                ImportReport import, RenderingRun run, TimeSpan elapsed)
            {
                Statements.Enqueue(statement);
                if (bundle.Failure is not null || run.StopReason != RunStopReason.Completed)
                    return;

                foreach (var (path, witness) in RenderingCheckRun.Cells(bundle).Values.SelectMany(c => RenderingCheckRun.Witnessed(c.Path, c.Cell)))
                    _witnesses.GetOrAdd(path, _ => new(StringComparer.Ordinal)).TryAdd(witness ?? "absent", PathCellTests.Decode(witness));
            }

        }

        /// <summary>
        /// The service as line 35's canned executor models it: each statement the reader sends read back as a form, its
        /// parameters the values bound (a stored spelling read back as written, a presence slot's null test as whether the
        /// value is null), and evaluated by <see cref="CosmosEval"/> on each document on the target; each document kept
        /// returned with the members the reader reads, a comparison's operand and an answered predicate's truth, as the
        /// service projects them. A document whose answer no row states is unmeasured; a statement holding a lone surrogate,
        /// which no target can be sent, is a problem.
        /// </summary>
        sealed class ServiceModel(IReadOnlyList<J.Obj> documents, RenderingTarget target, CosmosQuery built, IReadOnlyDictionary<string, SqlValue.Call> computed) : ICosmosQueryExecutor
        {

            readonly HashSet<string> _presence = [.. built.Parameters.Where(p => p.Value is CosmosDynamicValue { Presence: true }).Select(p => p.Name)];

            readonly IReadOnlyDictionary<string, string> _places = CosmosSqlFormReader.PlacesOf(computed.Values);

            readonly IReadOnlyList<(string Member, string Expression, bool Predicate)> _members = [.. Members(built)];

            public HashSet<int> Unmeasured { get; } = [];

            public List<string> Problems { get; } = [];

            public List<string> Statements { get; } = [];

            public void Reset()
            {
                Unmeasured.Clear();
                Problems.Clear();
                Statements.Clear();
            }

            static IEnumerable<(string, string, bool)> Members(CosmosQuery query)
            {
                IEnumerable<(string, string, bool)> Of(IEnumerable<CosmosOrderComparison> comparisons, IEnumerable<CosmosRecheck> rechecks) =>
                    comparisons.Where(c => c.Member is not null).Select(c => (c.Member!, c.Expression, false)).Concat(rechecks.SelectMany(Predicates));

                static IEnumerable<(string, string, bool)> Predicates(CosmosRecheck node) =>
                    node.Kind == CosmosRecheckKind.Predicate ? node.Member is null ? [] : [(node.Member, node.Expression!, true)] : node.Operands.SelectMany(Predicates);

                return Of(query.Order?.Comparisons ?? [], query.Order?.Rechecks ?? [])
                    .Concat(Of(query.Fallback?.Comparisons ?? [], query.Fallback?.Rechecks ?? []))
                    .Concat((query.Fallbacks ?? []).SelectMany(f => Of(f.Comparisons, f.Recheck is null ? [] : [f.Recheck])))
                    .DistinctBy(m => m.Item1);
            }

            public ValueTask<IClrCursor<JsonElement>> OpenAsync(CosmosQuery query, PartitionKey? partitionKey = null, CancellationToken cancellationToken = default)
            {
                Statements.Add(query.Sql);
                var stored = query.Stored ?? [];
                foreach (var parameter in query.Parameters)
                    if (parameter.Value is string text && CosmosEncodable.Unencodable(text) is not null)
                        Problems.Add($"{query.Sql} was sent {parameter.Name} holding a lone surrogate");

                var values = query.Parameters.Select(p => new CosmosParameter(p.Name, p.Value is string s && stored.Contains(p.Name) ? EmulatorStoredText.WrittenOf(s) : p.Value)).ToList();
                var form = Where(query.Sql) is { } where ? Read(where, values) : ServiceForm.ConstantOf(true);
                var rows = new List<string>();
                for (var k = 0; k < documents.Count; k++)
                {
                    if (form is null || CosmosEval.On(form, documents[k], target, computed) is not { } outcome)
                    {
                        Unmeasured.Add(k);
                        continue;
                    }

                    if (outcome == ServiceOutcomes.True && RowOf(k, values) is { } row)
                        rows.Add(row);
                }

                return ValueTask.FromResult<IClrCursor<JsonElement>>(ListCursor.Documents(rows));
            }

            /// <summary>A kept document as the service projects it: its number, and each member the reader reads, a computed place's by the function rows (<see cref="CosmosEval.Place"/>); none where a member's value is unknown.</summary>
            string? RowOf(int k, IReadOnlyList<CosmosParameter> values)
            {
                var row = new StringBuilder("{\"").Append(Row).Append("\":").Append(k.ToString(CultureInfo.InvariantCulture));
                foreach (var (member, expression, predicate) in _members)
                {
                    J? value;
                    if (predicate)
                    {
                        if (Read(expression, values) is not { } answered || CosmosEval.On(answered, documents[k], target, computed) is not { } outcome)
                        {
                            Unmeasured.Add(k);
                            return null;
                        }

                        value = outcome switch { ServiceOutcomes.True => new J.Bool(true), ServiceOutcomes.False => new J.Bool(false), _ => null };
                    }
                    else if (Read("IS_DEFINED(" + expression + ")", values) is { Kind: ServiceFormKind.Test, Path: { } path }
                        && (computed.TryGetValue(path, out var call) ? CosmosEval.Place(call, documents[k], target) : (true, CosmosEval.At(documents[k], path))) is (true, var held))
                        value = held;
                    else
                    {
                        Unmeasured.Add(k);
                        return null;
                    }

                    if (value is not null)
                        row.Append(",\"").Append(member).Append("\":").Append(Documents.Json(value));
                }

                return row.Append('}').ToString();
            }

            /// <summary>A text read back as the form the service answers, each presence slot's null test as the constant it is; none where any of it is opaque.</summary>
            ServiceForm? Read(string text, IReadOnlyList<CosmosParameter> values)
            {
                var substituted = Presence().Replace(text, m => _presence.Contains(m.Groups[1].Value)
                    ? values.FirstOrDefault(p => p.Name == m.Groups[1].Value).Value is null ? "true" : "false"
                    : m.Value);
                var read = CosmosSqlFormReader.Read(substituted, values, places: _places);
                return read.Form.Subforms.Any(f => f.Kind == ServiceFormKind.Opaque) ? null : read.Form;
            }

            /// <summary>A statement's <c>WHERE</c>, none where it has none.</summary>
            static string? Where(string sql)
            {
                var at = sql.IndexOf(" WHERE ", StringComparison.Ordinal);
                if (at < 0)
                    return null;

                var where = sql[(at + " WHERE ".Length)..];
                foreach (var clause in new[] { " ORDER BY ", " OFFSET " })
                    if (where.IndexOf(clause, StringComparison.Ordinal) is var end and >= 0)
                        where = where[..end];

                return where;
            }

        }

        [GeneratedRegex(@"IS_NULL\((@[A-Za-z0-9_]+)\)")]
        private static partial Regex Presence();

    }

}
