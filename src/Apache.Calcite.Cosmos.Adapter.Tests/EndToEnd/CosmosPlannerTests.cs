using System;
using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Sql;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Rendering;
using Apache.Calcite.Cosmos.Adapter.Tests.Facts.Saturation;
using Apache.Calcite.Cosmos.Facts.Rendering;
using Apache.Calcite.Cosmos.Facts.Saturation;

using FluentAssertions;

using org.apache.calcite.avatica.util;
using org.apache.calcite.config;
using org.apache.calcite.jdbc;
using org.apache.calcite.plan;
using org.apache.calcite.plan.volcano;
using org.apache.calcite.prepare;
using org.apache.calcite.rel;
using org.apache.calcite.rex;
using org.apache.calcite.sql.fun;
using org.apache.calcite.sql.parser;
using org.apache.calcite.sql.validate;
using org.apache.calcite.sql2rel;
using Xunit;
using Xunit.Sdk;


namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// Drives the Volcano planner over real SQL with the Cosmos rule set registered, asserting that
    /// the planner actually selects the Cosmos nodes.
    /// </summary>
    /// <remarks>
    /// The rule predicates and each node's rendering are covered elsewhere. What is checked here is
    /// the step between them: that the planner reaches a plan wholly in the Cosmos convention, and
    /// that the plan renders to the expected statement.
    /// </remarks>
    public class CosmosPlannerTests
    {

        /// <remarks>
        /// The full text and vector paths are declared because the declaration is what decides the
        /// vector function's legality and the full text functions' price: a container that says
        /// nothing about a path is one whose full text predicate the service answers by scanning,
        /// and whose <c>VECTORDISTANCE</c> it refuses. Every statement here that names one names a
        /// declared path, and <see cref="AFullTextPredicateOverAnUndeclaredPathIsPushedDownAndPricedAsAScan"/>
        /// is the other half.
        /// </remarks>
        static readonly CosmosContainerMetadata Products = TestReasoning.Bind(new CosmosContainerMetadata(
            "products",
            new[] { "/category" },
            new[]
            {
                new CosmosCompositeIndex(new[]
                {
                    new CosmosCompositeIndexPath("/id", false),
                    new CosmosCompositeIndexPath("/_ts", false),
                }),
            },
            fullTextPaths: new[] { "/name", "/tags" },
            vectorPaths: new[] { "/a" }));

        /// <summary>
        /// The same container with <c>name</c> and <c>category</c> declared printable ASCII and nothing more: what a case
        /// fold asks of the characters it folds, beside the rendering it reads, which stays undeclared.
        /// </summary>
        static readonly CosmosContainerMetadata AsciiProducts = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
            """{ "type": "object", "properties": { "name": { "pattern": "^[ -~]*$" }, "category": { "pattern": "^[ -~]*$" } } }""")));

        /// <summary>
        /// The same with <c>category</c> declared a string too: what the value the service holds there, cast to text, is
        /// the characters of.
        /// </summary>
        static readonly CosmosContainerMetadata AsciiStringProducts = Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
            """{ "type": "object", "properties": { "category": { "type": "string", "pattern": "^[ -~]*$" } } }""")));

        CosmosTable _table = null!;

        public CosmosPlannerTests()
        {
            _table = new CosmosTable(Products);
        }

        RelNode PlanLogical(string sql)
        {
            var typeFactory = new JavaTypeFactoryImpl();

            var rootSchema = CalciteSchema.createRootSchema(false);
            rootSchema.add("products", _table);


            var properties = new java.util.Properties();
            properties.setProperty("caseSensitive", "true");

            var catalogReader = new CalciteCatalogReader(
                rootSchema,
                java.util.Collections.emptyList(),
                typeFactory,
                new CalciteConnectionConfigImpl(properties));

            var parsed = SqlParser.create(sql, SqlParser.config().withUnquotedCasing(Casing.UNCHANGED)).parseQuery();

            // Chained so that a query can name the adapter's own functions. Calcite's standard table has
            // nothing to resolve IS_DEFINED or FULLTEXTCONTAINS to, and this is the seam a caller wires
            // the same way.
            //
            // The shared full text table is chained beside it, which is what a host assembling its own
            // planner does -- and this harness is one. A connection takes the other route instead,
            // CosmosSchema declaring the same names where the catalog reader looks; that one is
            // CosmosConnectionFunctionTests. One route or the other and never both, for the reason the
            // package records: two candidates for one name reach a type-precedence pass a single
            // candidate skips, and an ARRAY argument throws there rather than declining.
            var operators = org.apache.calcite.sql.util.SqlOperatorTables.chain(
                SqlStdOperatorTable.instance(),
                Apache.Calcite.Cosmos.Adapter.Sql.CosmosOperators.Instance,
                Apache.Calcite.FullText.Sql.FullTextOperatorTable.Instance());

            var validator = SqlValidatorUtil.newValidator(
                operators, catalogReader, typeFactory, SqlValidator.Config.DEFAULT);

            var planner = new VolcanoPlanner();
            planner.addRelTraitDef(ConventionTraitDef.INSTANCE);

            var cluster = RelOptCluster.create(planner, new RexBuilder(typeFactory));
            var converter = new SqlToRelConverter(null, validator, catalogReader, cluster, StandardConvertletTable.INSTANCE, SqlToRelConverter.config());

            // project(), not rel. Ordering by an expression outside the select list makes
            // SqlToRelConverter carry it as an extra column and record in the RelRoot that it is not
            // output; project() is what applies that, and is what a real consumer uses. Taking rel
            // leaves the column at the root, which for a scoring function is the difference between a
            // plan that can be implemented and one that cannot — Cosmos will not project a score.
            // It is a no-op wherever the mapping is trivial, which is every other query here.
            return converter.convertQuery(validator.validate(parsed), false, true).project();
        }

        /// <summary>
        /// Plans a statement and asks the planner for the best plan wholly in the Cosmos convention.
        /// </summary>
        RelNode PlanToCosmos(string sql)
        {
            var logical = PlanLogical(sql);
            var planner = (VolcanoPlanner)logical.getCluster().getPlanner();

            foreach (var rule in CosmosRules.GetRules(_table.Convention))
                planner.addRule(rule);

            var desired = logical.getTraitSet().replace(_table.Convention).simplify();
            planner.setRoot(planner.changeTraits(logical, desired));

            return planner.findBestExp();
        }

        /// <summary>
        /// Renders a planned tree to the statement it would execute.
        /// </summary>
        string Render(RelNode rel)
        {
            var implementor = new CosmosImplementor(rel.getCluster().getRexBuilder(), _table.Container);
            implementor.Visit(rel);
            return implementor.Build().Sql;
        }

        static string Plan(RelNode rel) => RelOptUtil.toString(rel).Trim().Replace("\r\n", "\n");

        /// <summary>
        /// Renders a planned tree to the full query, including anything recovered about execution.
        /// </summary>
        CosmosQuery Query(RelNode rel)
        {
            var implementor = new CosmosImplementor(rel.getCluster().getRexBuilder(), _table.Container);
            implementor.Visit(rel);
            return implementor.Build();
        }

        // ── Through a view's cast to text ─────────────────────────────────────────

        /// <summary>
        /// The whole point of the exercise, end to end: a view exposing the partition key as text runs
        /// against one partition rather than every one.
        /// </summary>
        /// <remarks>
        /// The predicate is in the statement as well. Routing chooses which partitions are visited and
        /// filters nothing, so the rows are decided by the same comparison either way — which is why
        /// this is a cost change and not a behaviour change.
        /// </remarks>
        [Fact]
        public void ACastToTextOverThePartitionKeyConfinesExecution()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(c.\"$.category\" AS VARCHAR) = 'bikes'"));

            query.PartitionKeyValues.Should().Equal("bikes");
            query.Sql.Should().Contain("WHERE (c.category = @p0)");
        }

        [Fact]
        public void ACastToTextOverAnOrdinaryPathPushesAsAComparison()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = 'bikes'"))
                .Should().Contain("WHERE (c.label = @p0)");
        }

        /// <remarks>
        /// Text a stored number renders as, which a <c>VARIANT</c> does not render: Calcite casts a <c>VARIANT</c>'s
        /// number and boolean to null (<c>Calcite.CastOfARawValueToText</c>), so the cast's text is the stored string
        /// alone, and since the switch (h15) S writes the comparison exact, where the translator refused it, reading the
        /// cast as an accessor's text, which renders the number too
        /// (<see cref="ACastAgainstTextANumberRendersAsIsNotTakenOverAJsonAccessor"/>). The routing is taken: the facts
        /// graph keeps by what the cast's column answers, so the key holds the stored string "30" alone, and the query is
        /// sent to its partition.
        /// </remarks>
        [Fact]
        public void ACastAgainstTextANumberRendersAsIsTakenOverAVariant()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(c.\"$.category\" AS VARCHAR) = '30'"));

            query.PartitionKeyValues.Should().Equal("30");
            query.Sql.Should().Contain("WHERE (c.category = @p0)");
            query.Parameters.Select(p => p.Value).Should().Equal("30");
        }

        /// <remarks>
        /// A cast to a number converts, and no Cosmos comparison reproduces that — so it is declined
        /// and Calcite answers it over the whole container. Slower, and the rows SQL says.
        /// </remarks>
        [Fact]
        public void ACastToANumberIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) = 30");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        // ── A number compared through a cast ──────────────────────────────────────
        //
        // A numeric cast of text and RETURNING DECIMAL parse a string Calcite then compares, where the service compares
        // none. Since the switch (h15) S writes the guarded pair (C4n and C2 at h09, the owner's 2026-10-24 decision): the
        // comparison where the path holds a number, every other defined value kept. Where S proves no pair implied beneath,
        // past 2^53 and through RETURNING DECIMAL, the filter beneath declines the pair's CASE and the split rule pushes
        // its weaker form, the path's presence (DESIGN.md, Site W). The translator's window, which bounded the raw value by
        // what the cast moves it by, is not reproduced. RU, never rows: the comparison is Calcite's above.

        /// <summary>
        /// A number compared through a numeric cast within 2^53 sends the guarded pair, and is rechecked above.
        /// </summary>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) = 30", "=")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) > 10", ">")]
        [InlineData("10 < CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER)", ">")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) <= 30.5", "<=")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) = 2147483647", "=")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) = 4503599627370495", "=")]
        public void ANumberComparedThroughACastSendsTheGuardedPair(string comparison, string op)
        {
            var best = PlanToAsync($"SELECT * FROM products AS c WHERE {comparison}");
            var query = Query(FindCosmos(best));

            query.Sql.Should().EndWith($"WHERE (IS_DEFINED(c.price) AND (NOT IS_NUMBER(c.price) OR (c.price {op} @p0)))", query.Sql);
            query.Parameters.Should().ContainSingle();
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's: " + Plan(best));
        }

        /// <summary>
        /// One past 2^53, or through <c>RETURNING DECIMAL</c>, sends the path's presence alone, and is rechecked above.
        /// </summary>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS BIGINT) = 9007199254740993")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) = 1152921504606846976")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) = 30")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) > 30")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) = 30.5")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) = 1152921504606846976")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) = 2.9999999999999999")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL(19, 18)) = 50")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL(19, 18)) = 5")]
        public void ANumberComparedThroughACastSendsThePathsPresence(string comparison)
        {
            var best = PlanToAsync($"SELECT * FROM products AS c WHERE {comparison}");
            var query = Query(FindCosmos(best));

            query.Sql.Should().EndWith("WHERE IS_DEFINED(c.price)", "S proves no pair implied beneath: " + query.Sql);
            query.Parameters.Should().BeEmpty();
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's: " + Plan(best));
        }

        /// <summary>
        /// A cast the loader reads as opaque sends nothing: a target that wraps, rounds or raises, a date, and a cast
        /// Calcite widens around another.
        /// </summary>
        /// <remarks>
        /// <c>SMALLINT</c> and <c>TINYINT</c> wrap rather than saturate, <c>FLOAT</c> and <c>REAL</c> round to float
        /// precision, <c>DECIMAL</c> raises where the value does not fit, and nothing is known of where a date lands, so
        /// the IR holds each cast as one opaque term and S proves no presence beneath it, where the translator pushed the
        /// path's: an O7 listed loss (J's presence unproven to S) until the loader reads them. RU, never rows. A literal
        /// beyond the target's range is wider than the target, so Calcite compares
        /// <c>CAST(CAST(… AS INTEGER) AS BIGINT)</c>, a cast of a cast the loader reads as opaque too.
        /// </remarks>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS SMALLINT) = 30")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS TINYINT) = 30")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS REAL) = 30")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS FLOAT) = 30")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DECIMAL(10, 2)) = 30")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.when') AS DATE) = DATE '2020-01-01'")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) > -3000000000")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) >= -3000000000")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) < 3000000000")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) <= 3000000000")]
        public void ACastTheLoaderReadsAsOpaqueSendsNothing(string comparison)
        {
            var best = PlanToAsync($"SELECT * FROM products AS c WHERE {comparison}");
            var sql = Query(FindCosmos(best)).Sql;

            sql.Should().NotContain("WHERE", "S proves nothing beneath an opaque term: " + sql);
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's: " + Plan(best));
        }

        /// <summary>
        /// A typed <c>BIGINT</c> compared with a literal past 2^53 is declined, and sends the path's presence.
        /// </summary>
        /// <remarks>
        /// The service reads a number past 2^53 as a double, so whether a stored integer equals the literal, or is above
        /// it, turns on a rounding S holds no row for: Unproven on its merits, O2's listed residue. The translator sent
        /// <c>= 1152921504606846977</c> as a long and <c>&gt; 1152921504606846976</c> as a decimal; both now stay in
        /// process above the path's presence.
        /// </remarks>
        [Theory]
        [InlineData("= 1152921504606846977")]
        [InlineData("> 1152921504606846976")]
        public void ATypedBigintComparedPastTwoToTheFiftyThirdIsDeclined(string comparison)
        {
            var best = PlanToAsync("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING BIGINT) " + comparison);
            var query = Query(FindCosmos(best));

            query.Sql.Should().EndWith("WHERE IS_DEFINED(c.price)", query.Sql);
            query.Parameters.Should().BeEmpty();
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's: " + Plan(best));
        }

        /// <summary>
        /// Nothing written over <c>RETURNING DECIMAL</c> reaches the service but a filter's presence: a column, a sort key,
        /// a grouping key and arithmetic are Calcite's, and an inequality or a null test sends what it implies of the path.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Each read the path for the parse. The column, and the grouping and the sort over it, sent back the stored string
        /// where the plan declared a number, and the statement failed to read where Calcite answers the number the
        /// string spells; the null test and the inequality took <c>IS_NUMBER</c> as the clause's null set and lost the
        /// string. Measured against the emulator, in the differential corpus. A parsing <c>RETURNING</c> addresses no
        /// path, so each is Calcite's, and S weakens a filter over it to the path's presence, or to its being a defined
        /// non-null where the clause is tested for null.
        /// </para>
        /// <para>
        /// The control is <c>RETURNING INTEGER</c>, which asserts its type and is written as the path, through its type's
        /// test — see <see cref="AScalarReturningAccessorIsGuardedByItsTypesTest"/>.
        /// </para>
        /// </remarks>
        [Fact]
        public void NothingElseOverADecimalReturningIsPushed()
        {
            const string Price = "JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL)";

            foreach (var sql in new[]
            {
                $"SELECT c.\"id\", {Price} AS \"p\" FROM products AS c",
                $"SELECT c.\"id\" FROM products AS c ORDER BY {Price}",
                $"SELECT {Price} AS \"p\", COUNT(*) AS \"n\" FROM products AS c GROUP BY {Price}",
                $"SELECT c.\"id\", {Price} * 2 AS \"p\" FROM products AS c",
            })
            {
                var best = PlanToAsync(sql);
                Render(FindCosmos(best)).Should().NotContain("c.price", "the parse is Calcite's: " + sql + "\n" + Plan(best));
            }

            Render(FindCosmos(PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE {Price} <> 30"))).Should().EndWith("WHERE IS_DEFINED(c.price)");
            Render(FindCosmos(PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE {Price} IS NOT NULL"))).Should().EndWith("WHERE (IS_DEFINED(c.price) AND NOT IS_NULL(c.price))");

            Render(FindCosmos(PlanToAsync("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c")))
                .Should().Be("SELECT VALUE { \"id\": c.id, \"p\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c", "an asserted type is the value at the path, where it is of that type");
        }

        // ── Partition key recovery ────────────────────────────────────────────────

        /// <remarks>
        /// Naming the partition key confines execution to one physical partition rather than
        /// fanning out across every one. It changes nothing about the statement itself.
        /// </remarks>
        [Fact]
        public void PredicateOnThePartitionKeyIsRecovered()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes'"));

            query.PartitionKeyValues.Should().Equal("bikes");
            query.Sql.Should().Contain("WHERE (c.category = @p0)");
        }

        /// <remarks>
        /// A single trailing wildcard is a prefix match, which the index serves as
        /// <c>STARTSWITH</c> where <c>LIKE</c> is a scan.
        /// </remarks>
        [Fact]
        public void PrefixLikeIsPushedAsStartsWith()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" LIKE 'bi%'"));

            query.Sql.Should().Contain("STARTSWITH(c.category, @p0)");
        }

        /// <remarks>
        /// The batch counterpart of the point read: <c>pk = … AND id IN (…)</c> is a set of
        /// documents, which <c>ReadManyItemsAsync</c> answers charged as point reads. The <c>IN</c>
        /// arrives from the planner as a <c>SEARCH</c>, which is why this is asserted from real SQL
        /// rather than a hand-built predicate.
        /// </remarks>
        [Fact]
        public void ASetOfIdsWithThePartitionKeyIsRecoveredAsABatchOfPointReads()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" IN ('a', 'b')"));

            query.PointReadIds.Should().Equal("a", "b");
            query.PartitionKeyValues.Should().Equal("bikes");
            query.PartitionKeyIsComplete.Should().BeTrue();
        }

        /// <remarks>
        /// The reads are blind, so anything beyond the pinned predicate withdraws them and the
        /// statement runs as the query it already is.
        /// </remarks>
        [Fact]
        public void AResidualPredicateWithdrawsTheBatchOfPointReads()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" IN ('a', 'b') AND c.\"_ts\" > 5"));

            query.PointReadIds.Should().BeNull();
            query.PartitionKeyValues.Should().Equal("bikes");
        }

        /// <remarks>
        /// <para>
        /// The same residual, written by a second filter rather than beside the pinning equalities —
        /// a view's <c>WHERE</c> queried from outside by partition key and <c>id</c>. The planner
        /// keeps the two filters apart and both reach the service, conjoined into one
        /// <c>WHERE</c>; the extractor read only the outer one, so the read was offered and returned
        /// the document the view excludes (review probe H6c, measured on the emulator).
        /// </para>
        /// <para>
        /// Both orders, and both reads: the view's filter beneath the pinning one, and a filter above
        /// the pinning one, which conjoins after the read was offered (H5b).
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"$.category\" AS \"cat\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) IS NULL) AS t WHERE t.\"cat\" = 'shoes' AND t.\"id\" = '3'")]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"$.category\" AS \"cat\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 200) AS t WHERE t.\"cat\" = 'bikes' AND t.\"id\" IN ('1', '2')")]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" IN ('1', '2')) AS t WHERE t.\"p\" > 200")]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"_ts\" FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" = '1') AS t WHERE t.\"_ts\" > 5")]
        public void AFilterStackedOnThePinningOneWithdrawsTheReads(string sql)
        {
            var best = PlanToCosmos(sql);
            var query = Query(best);

            Plan(best).Split("CosmosFilter").Length.Should().Be(3, "the shape under test is two filters reaching the service: " + Plan(best));
            query.PointReadId.Should().BeNull("the WHERE carries a conjunct the pinning filter did not write: " + query.Sql);
            query.PointReadIds.Should().BeNull("the WHERE carries a conjunct the pinning filter did not write: " + query.Sql);
            query.PartitionKeyIsComplete.Should().BeTrue("the partition key still routes the query");
        }

        /// <remarks>
        /// <para>
        /// A batch returns a row per document and <c>DISTINCT</c> a row per value, so two documents
        /// sharing a <c>_ts</c> came back as two identical rows — soundness probe P22c, measured on
        /// the emulator. <c>_ts</c> is the case that reached it: the service writes it on every
        /// document, so the distinct binds the path and the converter could read it out of each
        /// document, and nothing else withdrew the read.
        /// </para>
        /// <para>
        /// The statement keeps the partition key it pinned and runs as the query it already is.
        /// </para>
        /// </remarks>
        [Fact]
        public void ADistinctWithdrawsTheBatchOfPointReads()
        {
            var query = Query(PlanToCosmos("SELECT DISTINCT c.\"_ts\" FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" IN ('a', 'b')"));

            query.Sql.Should().StartWith("SELECT DISTINCT VALUE { \"_ts\": c._ts } FROM products c WHERE ");
            query.PointReadIds.Should().BeNull();
            query.PointReadId.Should().BeNull();
            query.PartitionKeyValues.Should().Equal("bikes");
        }

        [Fact]
        public void PredicateOnANonPartitionKeyRecoversNothing()
        {
            Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x'")).PartitionKeyValues.Should().BeNull();
        }

        [Fact]
        public void QueryWithoutAPredicateRecoversNothing()
        {
            Query(PlanToCosmos("SELECT * FROM products")).PartitionKeyValues.Should().BeNull();
        }

        // ── The planner selects Cosmos nodes ──────────────────────────────────────

        [Fact]
        public void ScanAlonePlansInTheCosmosConvention()
        {
            var best = PlanToCosmos("SELECT * FROM products");

            Plan(best).Should().Contain("CosmosTableScan");
            best.getConvention().Should().BeSameAs(_table.Convention);
        }

        [Fact]
        public void FilterIsSelectedByThePlanner()
        {
            var best = PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x'");

            Plan(best).Should().Contain("CosmosFilter");
            Render(best).Should().Contain("WHERE (c.id = @p0)");
        }

        [Fact]
        public void ProjectIsSelectedByThePlanner()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c");

            Plan(best).Should().Contain("CosmosProject");
            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c");
        }

        [Fact]
        public void FilterAndProjectPlanTogether()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" = 'bikes'");
            var sql = Render(best);

            sql.Should().StartWith("SELECT VALUE { \"id\": c.id } FROM products c WHERE ");
            sql.Should().Contain("c.category = @p0");
        }

        /// <remarks>
        /// The container declares a composite index over (/id, /_ts), so this multi-key sort is
        /// legal and the rule may fire.
        /// </remarks>
        [Fact]
        public void SortIsSelectedWhenTheCompositeIndexPermitsIt()
        {
            var best = PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" IN ('a', 'b') ORDER BY c.\"id\", c.\"_ts\"");

            Plan(best).Should().Contain("CosmosSort");
            Render(best).Should().Contain("ORDER BY c.id ASC, c._ts ASC");
        }

        /// <summary>
        /// The end of the chain: an array traversal planned from SQL, selected by the planner, and
        /// rendered to Cosmos SQL.
        /// </summary>
        [Fact]
        public void UnnestIsSelectedByThePlanner()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t");

            Plan(best).Should().Contain("CosmosUnnest");
            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c JOIN t0 IN c.tags");
        }

        /// <summary>
        /// The traversal a host actually plans: the array reached through a projection below the
        /// correlate rather than off the scan.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The test above plans the array expression straight off the scan, which is what a bare
        /// Volcano planner produces and not what a host does. Calcite's own rule set hoists the
        /// traversed array into a projection on the correlate's left, and the traversal is then above
        /// a projection — which the statement can express, because Cosmos evaluates <c>SELECT</c>
        /// after <c>JOIN</c>, as long as the element is added to the object being constructed.
        /// </para>
        /// <para>
        /// A sub-select is how that shape is reached here without borrowing the host's rules. It is
        /// the same shape and it failed the same way: while the traversal refused to sit above a
        /// projection, no consumer could unnest an array at all, whatever the SQL said. See
        /// ikvmnet/calcite-cosmos#36.
        /// </para>
        /// </remarks>
        [Fact]
        public void UnnestOverAHoistedArrayCarriesTheElement()
        {
            var best = PlanToAsync("SELECT c.\"id\", CAST(t AS VARCHAR) FROM (SELECT p.\"id\", p.\"DOC\" FROM products AS p) AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t");

            Plan(best).Should().Contain("CosmosUnnest");

            // The element is the last property, and it is the whole point: without it the statement
            // returns the projected object the traversal was written under, one column short.
            Render(FindCosmos(best)).Should().Be("SELECT VALUE { \"id\": c.id, \"DOC\": c, \"EXPR$0\": t0 } FROM products c JOIN t0 IN c.tags");
        }

        /// <summary>
        /// A predicate over the traversed element is answered by the service rather than by the plan.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Cosmos evaluates <c>WHERE</c> after <c>JOIN</c>, so a predicate over the element is an
        /// ordinary <c>WHERE</c> over the traversal alias. Reaching it takes two steps: a query writes
        /// the predicate above the correlate, <c>CosmosFilterCorrelateRule</c> pushes it inside, and
        /// <c>CosmosUnnestRule</c> reads it back out as a <c>CosmosFilter</c> over the traversal.
        /// </para>
        /// <para>
        /// Without them the predicate stayed outside and every element of every document crossed the
        /// wire to be discarded here. See ikvmnet/calcite-cosmos#36.
        /// </para>
        /// </remarks>
        [Fact]
        public void APredicateOverTheTraversedElementIsPushedAsAWhere()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t WHERE CAST(t AS VARCHAR) = 'steel'");

            Plan(best).Should().Contain("CosmosUnnest");
            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c JOIN t0 IN c.tags WHERE (t0 = @p0)");
        }

        // ── Reaching an array through the document column ─────────────────────────────
        //
        // UNNEST takes an ARRAY, a MULTISET, a MAP or an ANY, and refuses a string. JSON_QUERY is typed
        // VARCHAR and is refused outright by the validator. StringToArray is the composition that gets
        // past that, being typed ANY, and neither call survives into the statement.

        /// <summary>
        /// An array reached through <c>DOC</c> traverses at the service.
        /// </summary>
        /// <remarks>
        /// Cosmos's own <c>StringToArray</c> takes a string and is <c>undefined</c> over an array, so
        /// eliding the call is what makes the statement run rather than merely what makes it cheaper.
        /// The path already holds the array; there is nothing at the service left to convert.
        /// </remarks>
        [Fact]
        public void AnArrayReachedThroughTheDocumentColumnIsTraversed()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t");

            Plan(best).Should().Contain("CosmosUnnest");
            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c JOIN t0 IN c.tags");
        }

        /// <summary>
        /// And a predicate over the element pushes with it.
        /// </summary>
        [Fact]
        public void APredicateOverAnElementReachedThroughTheDocumentColumnIsPushed()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t WHERE CAST(t AS VARCHAR) = 'steel'");

            Plan(best).Should().Contain("CosmosUnnest");
            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c JOIN t0 IN c.tags WHERE (t0 = @p0)");
        }

        /// <summary>
        /// An array whose member's name holds U+0000 is traversed at the service only where the name is stored as it is
        /// spelled: the emulator stores it escaped, so a <c>JOIN</c> over the spelled name would read nothing and lose
        /// every row, and the traversal stays in process there (DESIGN.md, <i>What the emulator is sent is what it
        /// stores</i>).
        /// </summary>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, true)]
        [InlineData(CosmosServiceTarget.Emulator, false)]
        public void AnArrayNamedWithAnEscapeIsTraversedOnlyWhereItsNameIsStoredAsSpelled(CosmosServiceTarget target, bool traversed)
        {
            _table = new CosmosTable(Products.WithServiceTarget(target));

            var plan = Plan(PlanToAsync("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", U&'$[\"m\\0000\"]'))) AS t"));

            plan.Contains("CosmosUnnest").Should().Be(traversed, plan);
        }

        /// <summary>
        /// A member or a selected column whose name holds a lone surrogate is read in process under every target: the SDK
        /// encodes a statement as UTF-8 and cannot encode one, so a statement naming it cannot be sent.
        /// </summary>
        [Theory]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", U&'$.o[''a\\D800b'']') = 'v'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", U&'$.o[''a\\D800b'']') IS NULL")]
        [InlineData("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", U&'$.o[''a\\D800b'']') AS v FROM products AS c")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_QUERY(c.\"DOC\", '$.o' RETURNING ANY)[U&'a\\D800b'] IS NOT NULL")]
        [InlineData("SELECT c.\"id\" AS U&\"a\\D800b\" FROM products AS c")]
        public void ANameHoldingALoneSurrogateIsReadInProcess(string sql)
        {
            foreach (var target in new[] { CosmosServiceTarget.Azure, CosmosServiceTarget.Emulator })
            {
                _table = new CosmosTable(Products.WithServiceTarget(target));

                var best = PlanToAsync(sql);
                var sent = Render(FindCosmos(best));

                sent.Should().NotContain("\uD800", $"under {target} nothing sent names the member: {sent}");
            }
        }

        /// <summary>
        /// <c>StringToArray</c> over anything but a <c>JSON_QUERY</c> read as text is the service's own function and is
        /// not elided, so nothing traverses the path.
        /// </summary>
        /// <remarks>
        /// The restriction that keeps the elision honest. A caller naming a path that genuinely holds
        /// a string means Cosmos's function and means it to run; only the composition with a
        /// <c>JSON_QUERY</c> read as text, whose text is the fragment's, names an array that is already an array.
        /// A <c>JSON_VALUE</c>'s text is a scalar's and null over an array, so over one, however it is
        /// read, the call parses the string the path holds, and a traversal of the path would read the
        /// elements of an array the statement names nothing of. A <c>JSON_QUERY</c> returning an array type is no
        /// text but the array, over which the service's function is undefined, so the call has no elements where the
        /// path holds one.
        /// </remarks>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.tags') AS VARCHAR)")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.tags')")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.tags' RETURNING VARCHAR)")]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)")]
        [InlineData("JSON_QUERY(c.\"DOC\", '$.tags' RETURNING INTEGER ARRAY)")]
        public void StringToArrayOverAnythingButAJsonQueryReadAsTextDoesNotTraverse(string text)
        {
            var plan = Plan(PlanToAsync($"SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray({text})) AS t"));

            plan.Should().NotContain("CosmosUnnest", "the operand is no fragment's text, so the call is the service's own function rather than an address: " + plan);
        }

        /// <summary>
        /// An element predicate does not pin the partition key, however much it looks like one.
        /// </summary>
        /// <remarks>
        /// <c>products</c> is partitioned on <c>/category</c> and <c>t0</c> is not <c>c.category</c>,
        /// whatever the value compared to it. Routing on it would visit one partition and miss every
        /// document holding the tag elsewhere — a wrong answer rather than a slow one, and silent. The
        /// extractor refuses a path rooted at a traversal alias; this is that refusal reached from SQL.
        /// </remarks>
        [Fact]
        public void APredicateOverTheElementDoesNotPinThePartitionKey()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t WHERE CAST(t AS VARCHAR) = 'bikes'"));

            query.PartitionKeyValues.Should().BeNull();
            query.Sql.Should().Contain("WHERE (t0 = @p0)");
        }

        /// <summary>
        /// A predicate the service cannot express leaves the traversal pushed and stays above it.
        /// </summary>
        /// <remarks>
        /// The control for the two rules above, and the reason they are safe to register. A
        /// transformation adds an equivalence rather than replacing one, so the plan with the predicate
        /// still above the correlate survives — and where the predicate does not render, that is the
        /// plan the planner is left with. The traversal is not lost with it.
        /// </remarks>
        [Fact]
        public void AnUntranslatablePredicateOverTheElementLeavesTheTraversalPushed()
        {
            var plan = Plan(PlanToAsync("SELECT c.\"id\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t WHERE INITCAP(CAST(t AS VARCHAR)) = 'Steel'"));

            plan.Should().Contain("CosmosUnnest");
            plan.Should().Contain("INITCAP");
            plan.Should().NotContain("ClrCursorUncollect");
        }

        // ── Aggregation ───────────────────────────────────────────────────────────

        [Fact]
        public void GroupByWithCountIsSelectedByThePlanner()
        {
            var best = PlanToCosmos("SELECT c.\"$.category\", COUNT(*) FROM products AS c GROUP BY c.\"$.category\"");

            Plan(best).Should().Contain("CosmosAggregate");
            Render(best).Should().Contain("GROUP BY (IS_DEFINED(c.category) ? c.category : null)");
            Render(best).Should().Contain("COUNT(1)");
        }

        /// <remarks>
        /// <c>_ts</c> is service-guaranteed and therefore non-nullable, so Cosmos and SQL agree on
        /// the aggregate's value.
        /// </remarks>
        [Fact]
        public void AggregateOverANonNullableColumnIsSelected()
        {
            var best = PlanToCosmos("SELECT c.\"$.category\", MAX(c.\"_ts\") FROM products AS c GROUP BY c.\"$.category\"");

            Plan(best).Should().Contain("CosmosAggregate");
            Render(best).Should().Contain("MAX(c._ts)");
        }

        /// <remarks>
        /// The key is grouped and projected as the value the property has when it is there and as
        /// <c>null</c> when it is not, because SQL has one null where the service keeps an absent
        /// property apart from a present-and-null one. See <c>CosmosAggregate.GroupingKey</c>. The
        /// <c>WHERE</c> beside it still names the plain path, and so does the partition key it pins:
        /// nothing about a predicate needs the two brought together.
        /// </remarks>
        [Fact]
        public void GroupByRendersTheWholeStatement()
        {
            var sql = Render(PlanToCosmos("SELECT c.\"$.category\", COUNT(*) AS n FROM products AS c GROUP BY c.\"$.category\""));

            // Flat rather than an object constructor: Cosmos rejects an aggregate inside one.
            sql.Should().Be("SELECT (IS_DEFINED(c.category) ? c.category : null) AS \"$.category\", COUNT(1) AS \"n\" FROM products c GROUP BY (IS_DEFINED(c.category) ? c.category : null)");
        }

        /// <remarks>
        /// <para>
        /// A <c>HAVING</c> on a grouping key is a filter above the aggregate, which cannot bind —
        /// aggregate output has no document paths. <c>FILTER_AGGREGATE_TRANSPOSE</c> moves it below,
        /// where it is an ordinary <c>WHERE</c> the service applies before grouping, and where a
        /// predicate on the partition key confines execution the way it does anywhere else.
        /// </para>
        /// <para>
        /// And the <c>WHERE</c> says the key is there in every row grouped, so it is grouped as the
        /// plain path: the normalisation <see cref="GroupByRendersTheWholeStatement"/> shows brings an
        /// absent key and a null one together, and neither reaches the grouping. What the filter
        /// beneath establishes is what a grouping reads (L1); <c>CosmosDifferentialTests</c> holds the
        /// statement to Calcite, and its <c>&lt;&gt;</c> spelling.
        /// </para>
        /// </remarks>
        [Fact]
        public void HavingOnAGroupingKeyIsPushedAsAWhere()
        {
            var query = Query(PlanToCosmos(
                "SELECT c.\"$.category\", COUNT(*) AS n FROM products AS c GROUP BY c.\"$.category\" HAVING c.\"$.category\" = 'bikes'"));

            query.Sql.Should().Be("SELECT c.category AS \"$.category\", COUNT(1) AS \"n\" FROM products c WHERE (c.category = @p0) GROUP BY c.category");
            query.PartitionKeyValues.Should().Equal("bikes");
        }

        /// <remarks>
        /// <para>
        /// A call-less aggregate is a <c>DISTINCT</c>, and emitting it as one is what lets the sort
        /// join it: <c>GROUP BY</c> and <c>ORDER BY</c> cannot appear together, <c>DISTINCT</c> and
        /// <c>ORDER BY</c> can — measured against a real account, not only the emulator.
        /// </para>
        /// <para>
        /// Over <c>_ts</c> rather than a user path, and that is the null-placement rule rather than
        /// anything to do with the distinct: Calcite's ascending means nulls last and Cosmos sorts
        /// them first, so a nullable key is refused whatever sits below it. Every promoted user
        /// column is nullable today, so this combination reaches only the service's own columns
        /// until a column can be declared non-nullable.
        /// </para>
        /// </remarks>
        [Fact]
        public void DistinctAndOrderByPushAsOneStatement()
        {
            var sql = Render(PlanToCosmos("SELECT DISTINCT c.\"_ts\" FROM products AS c ORDER BY c.\"_ts\""));

            sql.Should().Be("SELECT DISTINCT VALUE { \"_ts\": c._ts } FROM products c ORDER BY c._ts ASC");
        }

        /// <remarks>
        /// <para>
        /// The other half: a <c>DISTINCT</c> of a path some documents lack keeps its sort in process,
        /// and the distinct itself still pushes. The key is grouped through the accessor's guard,
        /// <c>IS_NUMBER(p) ? p : null</c>, SQL's one null for the service's absent and null and for a
        /// value of another type, so the projected value is not the path and the distinct binds nothing
        /// a sort could name. (It was <c>IS_DEFINED(p) ? p : null</c> while the accessor was written
        /// bare, and grouped an object as itself; see <c>AScalarReturningAccessorIsGuardedByItsTypesTest</c>.)
        /// </para>
        /// <para>
        /// The rule used to decide on a binding that named the path, convert the sort, and leave
        /// implementation to refuse it — soundness probe P16, which failed with "the sort keys do not
        /// resolve to document paths" once the planner had already chosen the plan. <c>NULLS FIRST</c>
        /// is what reaches it: under Calcite's default placement a nullable key is declined anyway.
        /// </para>
        /// </remarks>
        [Fact]
        public void ASortOverADistinctOfAPathSomeDocumentsLackStaysAbove()
        {
            var best = PlanToAsync("SELECT DISTINCT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c ORDER BY 1 NULLS FIRST");
            var plan = Plan(best);

            plan.Should().Contain("ClrCursorSort", "the sort has no path to name: " + plan);

            var sql = Render(FindCosmos(best));

            sql.Should().StartWith("SELECT DISTINCT VALUE { \"p\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c");
            sql.Should().NotContain("ORDER BY");
        }

        /// <remarks>
        /// A filter over the same distinct is the binding's other reader, and the node behind it
        /// translates against the distinct's. Not a witness of the drift the test above is: the planner
        /// moves this filter beneath the distinct, and it rendered before the two encodings were one.
        /// Held here so that wherever the filter is left, the plan renders.
        /// </remarks>
        [Fact]
        public void AFilterOverADistinctOfAPathSomeDocumentsLackStillRenders()
        {
            var best = PlanToAsync("SELECT d.\"p\" FROM (SELECT DISTINCT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c) AS d WHERE d.\"p\" > 10");

            var sql = Render(FindCosmos(best));

            sql.Should().StartWith("SELECT DISTINCT VALUE { \"p\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c");
        }

        // ── The planner declines rather than guessing ─────────────────────────────

        /// <summary>
        /// An integer division stays in process, and the accessor beneath it is what goes down.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Calcite truncates an integer quotient toward zero and the service answers the fraction.
        /// Measured against the emulator, <c>price / 2 = 2</c> lost the document priced 5, and
        /// <c>price / 3</c> projected failed the read at <c>113.33333333333333</c>, which is not the
        /// integer the plan declared. A quotient Calcite computes in doubles is the service's
        /// quotient, and pushes.
        /// </para>
        /// <para>
        /// The control divides the integer accessor by a double, so that Calcite widens the integer
        /// it reads and the differential corpus can say the two agree. <c>RETURNING DOUBLE</c> would
        /// have been the obvious spelling and cannot be checked: over a stored integer Calcite raises
        /// rather than widening, the assertion ikvmnet/calcite-dotnet#120 records, so there is no
        /// oracle to agree with.
        /// </para>
        /// </remarks>
        [Fact]
        public void AnIntegerDivisionIsNotPushedDown()
        {
            var filtered = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 2 = 2");
            Render(FindCosmos(filtered)).Should().NotContain(" / ", "the quotient is Calcite's: " + Render(FindCosmos(filtered)));

            var projected = PlanToAsync("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 3 AS \"third\" FROM products AS c");
            Render(FindCosmos(projected)).Should().Be("SELECT VALUE { \"$f0\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c");

            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / CAST(3 AS DOUBLE) AS \"third\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"third\": ((IS_NUMBER(c.price) ? c.price : null) / @p0) } FROM products c");
        }

        /// <summary>
        /// A sum, difference, product or remainder Calcite types a decimal fraction stays in process.
        /// </summary>
        /// <remarks>
        /// Calcite computes <c>price * 1.1</c> exactly, in <c>DECIMAL</c>, and the service in doubles,
        /// where <c>1.1</c> is not <c>1.1</c>. Measured against the emulator, <c>price * 1.1 = 374</c>
        /// lost the document priced 340, whose product the service makes <c>374.00000000000006</c>,
        /// and the product projected came back the same way. An integer product is exact in doubles,
        /// and pushes.
        /// </remarks>
        [Fact]
        public void ArithmeticInDecimalFractionsIsNotPushedDown()
        {
            var filtered = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) * 1.1 = 374");
            Render(FindCosmos(filtered)).Should().NotContain(" * ", "the product is Calcite's: " + Render(FindCosmos(filtered)));

            var projected = PlanToAsync("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) + 0.1 AS \"p\" FROM products AS c");
            Render(FindCosmos(projected)).Should().Be("SELECT VALUE { \"$f0\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c");

            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) * 2 AS \"p\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"p\": ((IS_NUMBER(c.price) ? c.price : null) * @p0) } FROM products c");
        }

        /// <summary>
        /// A comparison read as a value stays in process, where SQL can answer it unknown.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Every form the comparison is written in is false somewhere SQL's is unknown: the service's
        /// equality over a JSON null, and the guard a <c>WHERE</c> puts on an inequality over an
        /// absent path. A <c>WHERE</c> discards the row for either. A column, a grouping key and an
        /// enclosing comparison do not. Measured against the emulator over products, whose category
        /// is null in one document and absent in another, <c>category = 'bikes'</c> projected was
        /// false for the null where Calcite answers null, and <c>(category &lt;&gt; 'bikes') =
        /// FALSE</c> kept both documents, which SQL discards.
        /// </para>
        /// <para>
        /// Typed <c>NOT NULL</c>, SQL cannot answer it unknown, and a comparison of the id pushes as it
        /// did. In a <c>CASE</c> condition the truth alone selects an arm, and that pushes too.
        /// </para>
        /// <para>
        /// Compared with <c>FALSE</c> in a <c>WHERE</c>, the comparison is its falsity, which S reads since the switch
        /// (h15) and writes exactly, the service's inequality negated: false over the null category and undefined over the
        /// absent one, each discarded as SQL discards it, and nothing rechecked.
        /// </para>
        /// </remarks>
        [Fact]
        public void AComparisonReadAsAValueIsNotPushedDown()
        {
            var projected = PlanToAsync("SELECT c.\"id\", c.\"$.category\" = 'bikes' AS \"b\" FROM products AS c");
            Render(FindCosmos(projected)).Should().NotContain("(c.category = ", "the comparison's value is Calcite's: " + Render(FindCosmos(projected)));

            var compared = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE (c.\"$.category\" <> 'bikes') = FALSE");
            Render(FindCosmos(compared)).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c WHERE (NOT (c.category != @p0))", "the comparison with FALSE is its falsity");

            Render(PlanToCosmos("SELECT c.\"id\" = '3' AS \"b\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"b\": (c.id = @p0) } FROM products c");

            Render(PlanToCosmos("SELECT CASE WHEN c.\"$.category\" <> 'bikes' THEN 'x' ELSE 'y' END AS \"b\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"b\": ((IS_DEFINED(c.category) AND NOT IS_NULL(c.category) AND (c.category != @p0)) ? @p1 : @p2) } FROM products c");
        }

        /// <remarks>
        /// Measured on the emulator, Cosmos <c>COUNT(x)</c> counts a JSON null where SQL excludes
        /// it, so the two disagree on any nullable column.
        /// </remarks>
        [Fact]
        public void CountOfANullableColumnIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT COUNT(c.\"$.category\") FROM products AS c");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// Not by any rule here: Calcite rewrites <c>COUNT(x)</c> over a non-nullable column to
        /// <c>COUNT(*)</c> before conversion, so what arrives is the argumentless form that is
        /// always safe. Pinned because it is why <see cref="CosmosAggregate.CanImplement"/> needs
        /// no non-nullable <c>COUNT(x)</c> case — that branch was probed and found dead.
        /// </remarks>
        [Fact]
        public void CountOfANonNullableColumnIsPushedDown()
        {
            var sql = Render(PlanToCosmos("SELECT COUNT(c.\"_ts\") AS n FROM products AS c"));

            sql.Should().Be("SELECT COUNT(1) AS \"n\" FROM products c");
        }

        /// <remarks>
        /// <c>SUM</c> over a set containing a JSON null returns undefined rather than ignoring it.
        /// </remarks>
        [Fact]
        public void SumOfANullableColumnIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT SUM(c.\"$.category\") FROM products AS c");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// Not pushed <em>whole</em>: the registered expansion rewrites this into an aggregate over
        /// an aggregate whose inner <c>GROUP BY</c> is pushable, but the finishing count has no
        /// Cosmos rendering, and a planner asked for a wholly-Cosmos plan cannot produce one. The
        /// partial form is covered in <see cref="Rel.Convert.CosmosAggregateSplitRuleTests"/>,
        /// where there is somewhere outside the convention for the count to live.
        /// </remarks>
        [Fact]
        public void DistinctAggregateIsNotPushedDownWhole()
        {
            var act = () => PlanToCosmos("SELECT COUNT(DISTINCT c.\"id\") FROM products AS c");

            act.Should().Throw<Exception>();
        }


        /// <remarks>
        /// UPPER has no Cosmos equivalent, so no rule converts the filter. With only Cosmos rules
        /// registered the planner cannot reach a plan at all, which is the correct outcome: in a
        /// real planning context the operator is left to Calcite's own runtime.
        /// </remarks>
        [Fact]
        public void UntranslatableFilterIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT * FROM products AS c WHERE INITCAP(c.\"id\") = 'X'");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// A multi-key sort with no matching composite index is rejected by the service, so the
        /// rule must not fire.
        /// </remarks>
        [Fact]
        public void SortWithoutAMatchingCompositeIndexIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT * FROM products AS c ORDER BY c.\"id\", c.\"$.category\"");

            act.Should().Throw<Exception>();
        }

        // ── A null placement the query itself has settled ─────────────────────────
        //
        // `category` is nullable and its placement conflicts with Cosmos in both directions, so
        // ordering by it is refused. A predicate that removes the nulls settles the conflict: with
        // none left there is nothing to place wrongly, whichever way each side would have placed
        // one. The predicate reaches the node as what the filter beneath establishes of the rows the
        // sort orders (L1, Metadata.CosmosRowFacts), so this is the planner deciding rather than the
        // renderer discovering.
        //
        // Suspended pending #165: `category` is now a VARIANT column, which CosmosSort declines to sort
        // outright — Calcite cannot order a VARIANT in process, so the placement question no longer
        // arises. The unlock tests below are skipped until a variant order lands upstream; the two
        // controls stay green, since a VARIANT sort is refused either way. The unlock over a document
        // path the container declares is CosmosDeclaredFactPlanningTests' (Clauses), and the
        // differential's over the ordering container.

        /// <remarks>
        /// The pair that carries the change. Both directions, both of Calcite's default placements,
        /// and both refused without the predicate — see
        /// <see cref="ANullableKeyIsStillRefusedWithoutTheGuarantee"/>.
        /// </remarks>
        [Fact(Skip = "#165: a promoted column is now VARIANT, and CosmosSort declines a sort keyed directly on one — Calcite cannot order a VARIANT in process. This verifies the nullable promoted-scalar sort, to re-enable when upstream defines a variant order.")]
        public void AnIsNotNullPredicateMakesANullableColumnASortKey()
        {
            Render(PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"$.category\" IS NOT NULL ORDER BY c.\"$.category\""))
                .Should().Contain("ORDER BY c.category ASC");

            Render(PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"$.category\" IS NOT NULL ORDER BY c.\"$.category\" DESC"))
                .Should().Contain("ORDER BY c.category DESC");
        }

        /// <summary>
        /// The predicate and the ordering leave as one statement, which is what makes the guarantee
        /// hold at the service rather than only in the plan.
        /// </summary>
        [Fact(Skip = "#165: a promoted column is now VARIANT, and CosmosSort declines a sort keyed directly on one — Calcite cannot order a VARIANT in process. Re-enable when upstream defines a variant order.")]
        public void ThePredicateAndTheOrderingPushAsOneStatement()
        {
            Render(PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"$.category\" IS NOT NULL ORDER BY c.\"$.category\""))
                .Should().Be("SELECT VALUE { \"id\": c.id, \"$.category\": c.category } FROM products c WHERE (IS_DEFINED(c.category) AND NOT IS_NULL(c.category)) ORDER BY c.category ASC");
        }

        /// <summary>
        /// The row limit becomes pushable at the same moment the ordering does, a limit being sound
        /// only once the ordering above it is.
        /// </summary>
        [Fact(Skip = "#165: a promoted column is now VARIANT, and CosmosSort declines a sort keyed directly on one — Calcite cannot order a VARIANT in process. Re-enable when upstream defines a variant order.")]
        public void TheRowLimitRidesAlongWithTheOrdering()
        {
            Render(PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"$.category\" IS NOT NULL ORDER BY c.\"$.category\" FETCH NEXT 10 ROWS ONLY"))
                .Should().Contain("ORDER BY c.category ASC OFFSET 0 LIMIT 10");
        }

        /// <remarks>
        /// The control. Without the predicate the same statement is refused, which is what says the
        /// tests above depend on the predicate rather than on anything else that changed.
        /// </remarks>
        [Fact]
        public void ANullableKeyIsStillRefusedWithoutTheGuarantee()
        {
            var act = () => PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c ORDER BY c.\"$.category\"");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// The guarantee has to be about the sort key. A predicate over a different column removes
        /// no null from the one being ordered by.
        /// </remarks>
        [Fact]
        public void APredicateOverAnotherColumnDoesNotUnlockTheSort()
        {
            var act = () => PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"id\" IS NOT NULL ORDER BY c.\"$.category\"");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// <para>
        /// The <c>IS NOT NULL</c> reaches the key — what the filter establishes is read through the
        /// projection that renders it, where Calcite's pulled-up predicates stopped at an accessor
        /// call — and settles the placement. What is left is the order itself: the column is the
        /// accessor's text, and the service orders the raw values, numbers numerically and before
        /// strings, which is one order only where the path holds a string. <c>products</c> declares
        /// nothing, so the sort stays in process.
        /// </para>
        /// <para>
        /// Over a container declaring the path a string the same statement pushes — see
        /// <c>CosmosDeclaredFactPlanningTests.AnIsNotNullMakesADeclaredStringASortKey</c>.
        /// </para>
        /// </remarks>
        [Fact]
        public void AnIsNotNullOverAnUndeclaredPathDoesNotUnlockItsSort()
        {
            var act = () => PlanToCosmos("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') IS NOT NULL ORDER BY JSON_VALUE(c.\"DOC\", '$.name')");

            act.Should().Throw<Exception>();
        }

        /// <remarks>
        /// <para>
        /// A filter that confines the key to text only a string renders as says what the declaration
        /// would have: every row the sort reads holds a string there, so the service's order is SQL's,
        /// and holds one at all, so there is no null to place. The sort reads what the filter beneath
        /// establishes (L1), and the membership reaches the service exactly — unambiguous text matches a
        /// stored string and nothing else.
        /// </para>
        /// <para>
        /// It pushed once before, before the sort asked how its key was read, and stayed in process
        /// while the sort read the declaration alone. <c>CosmosDifferentialTests</c> holds it to Calcite
        /// over products.
        /// </para>
        /// </remarks>
        [Fact]
        public void AFilterConfiningAKeyToStringsUnlocksItsSort()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') IN ('Sprint', 'Marathon', 'Slipper') ORDER BY JSON_VALUE(c.\"DOC\", '$.name')"));

            query.Sql.Should().EndWith("ORDER BY c.name ASC");
        }

        // ── Binding through a projection ────────────────────────

        /// <remarks>
        /// The control for the two below. The key is <c>id</c> rather than <c>category</c> because a
        /// nullable column is refused on its null placement, whatever the projection does.
        /// </remarks>
        [Fact]
        public void SortPushesPastAnAllPathProjection()
        {
            var best = PlanToCosmos("SELECT c.\"_ts\" AS \"i\" FROM products AS c ORDER BY c.\"_ts\"");

            Render(best).Should().Contain("ORDER BY c._ts ASC");
        }

        /// <remarks>
        /// A computed column has no document path, and the columns beside it still do. Binding per
        /// ordinal is what lets this sort push: the key names <c>id</c>, a plain path, and never reads
        /// the computed one. Bound all-or-nothing, as it was, the whole sort was declined.
        /// </remarks>
        [Fact]
        public void SortOnAPlainColumnPushesPastAComputedProjection()
        {
            var best = PlanToCosmos("SELECT c.\"id\" || '!' AS \"u\", c.\"_ts\" AS \"i\" FROM products AS c ORDER BY c.\"_ts\"");

            Render(best).Should().Contain("ORDER BY c._ts ASC");
        }

        /// <summary>
        /// An order over a column selected twice is made, at the service or in process: the projection is ordered by either
        /// column at once, and the planner files it beneath the statement's edge as ordered by none, so what leaves the
        /// statement claims no order its input does not keep.
        /// </summary>
        [Fact]
        public void AnOrderOverAColumnSelectedTwiceIsMade()
        {
            Render(FindCosmos(PlanToAsync("SELECT c.\"id\" AS \"a\", c.\"id\" AS \"b\" FROM products AS c ORDER BY \"a\" DESC")))
                .Should().EndWith(" FROM products c ORDER BY c.id DESC");
            Render(FindCosmos(PlanToAsync("SELECT c.\"_ts\" AS \"a\", c.\"_ts\" AS \"b\" FROM products AS c ORDER BY \"b\" FETCH FIRST 3 ROWS ONLY")))
                .Should().EndWith(" FROM products c ORDER BY c._ts ASC OFFSET 0 LIMIT 3");
        }

        /// <remarks>
        /// A function the service does not compute over a plain column stays in process, and the column goes down alone:
        /// <c>UPPER</c> over <c>id</c>, whose characters nothing proves ASCII, reads <c>{"id": c.id}</c> rather than every
        /// document whole, as a declined function over an accessor reads the accessor. With the sort, the key is read
        /// beside it. A sort over the plain column still pushes.
        /// </remarks>
        [Fact]
        public void APlainColumnBeneathADeclinedFunctionIsStillSent()
        {
            var best = PlanToAsync("SELECT UPPER(c.\"id\") AS \"u\" FROM products AS c");
            var sql = Render(FindCosmos(best));

            sql.Should().Contain("c.id").And.NotContain("\"DOC\"").And.NotContain("VALUE c FROM", "the documents are not read whole: " + sql);
            Plan(best).Should().Contain("UPPER(", "Calcite maps the case: " + Plan(best));

            var sorted = PlanToAsync("SELECT UPPER(c.\"id\") AS \"u\" FROM products AS c ORDER BY c.\"_ts\"");
            Render(FindCosmos(sorted)).Should().Contain("ORDER BY c._ts ASC").And.NotContain("\"DOC\"");
        }

        /// <remarks>
        /// The other half of the same rule: a sort that does read the computed column has nothing to
        /// order by, Cosmos being unable to address a projection alias, so it is refused — <b>at the
        /// rule</b>, which is what <c>CosmosConverterRule</c> requires. The rule derives its binding by
        /// walking the input rather than reading alias names off the input row type, so it declines here
        /// for the same reason implementation would, and no plan is produced to render.
        /// </remarks>
        [Fact]
        public void SortOnAComputedColumnIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT UPPER(c.\"id\") AS \"u\", c.\"id\" AS \"i\" FROM products AS c ORDER BY UPPER(c.\"id\")");

            act.Should().Throw<Exception>();
        }


        // ── Ordering by a column the query does not select ────────────────────────
        //
        // Calcite answers this in three nodes. Ordering by a column outside the select list makes it
        // an output first, and `RelRoot.project()` adds a projection above the sort to drop it again,
        // leaving projection over sort over projection. Cosmos answers it in one statement, which
        // holds one SELECT — so neither projection converts while the sort sits between them, and
        // without a rewrite the whole query declines and the container is read to answer it.
        //
        // The shape stayed out of the suite because reaching it needs a sort that pushes, and a
        // nullable key is refused on its null placement before the question is asked. `id` is not
        // nullable, which is what exposes it.

        /// <summary>
        /// A query ordering by a column it does not select leaves as one statement.
        /// </summary>
        /// <remarks>
        /// The transpose lifts the inner projection above the sort and the merge folds the two into
        /// one, which is the shape that converts. Asserting the statement rather than the plan is
        /// the point: planning wholly in the convention and rendering are the two things this used
        /// to fail at, in that order.
        /// </remarks>
        [Fact]
        public void OrderingByAColumnOutsideTheSelectListPushesAsOneStatement()
        {
            var best = PlanToCosmos("SELECT c.\"$.category\" FROM products AS c ORDER BY c.\"_ts\"");

            Plan(best).Should().Be(
                "CosmosProject($.category=[$4])\n" +
                "  CosmosSort(sort0=[$2], dir0=[ASC])\n" +
                "    CosmosTableScan(table=[[products]])",
                "the two projections fold into the one the statement has room for");

            Render(best).Should().Be("SELECT VALUE { \"$.category\": c.category } FROM products c ORDER BY c._ts ASC");
        }


        // ── What the subtree below has already written ────────────────────────────
        //
        // A statement holds one of each clause, and the service applies them in its own order rather
        // than the plan's. An operator is therefore pushable only onto a subtree that has not written
        // the clause it needs — and, where two clauses reorder instead of colliding, only onto one
        // whose rows it would still be reading. Each node refuses the pairing it cannot render; what
        // these ask is that the rule refuse it first, which is the difference between running the
        // operator in process and failing the query after the planner has committed to the plan.
        //
        // The binding walk reports the clauses, so every rule reads the same answer the implementor
        // will. Each case below reached its node and threw, bar one, which rendered.

        /// <remarks>
        /// A statement has one ORDER BY. The inner sort takes it and its page, and the outer one runs
        /// over the rows that come back.
        /// </remarks>
        [Fact]
        public void ASortIsNotPushedOntoASubtreeThatHasAlreadySorted()
        {
            var best = PlanToAsync("SELECT * FROM (SELECT * FROM products AS c ORDER BY c.\"_ts\" FETCH NEXT 5 ROWS ONLY) AS x ORDER BY x.\"_ts\"");
            var plan = Plan(best);

            plan.Should().Contain("ClrCursorSort", "the second ordering stays in process: " + plan);
            Render(FindCosmos(best)).Should().Contain("ORDER BY c._ts ASC OFFSET 0 LIMIT 5");
        }

        /// <summary>
        /// The one that did not throw: pushed onto a page, a sort renders into a statement that
        /// answers a different question.
        /// </summary>
        /// <remarks>
        /// Cosmos applies OFFSET/LIMIT after ORDER BY, so folding this sort in asks the service to
        /// order the container and then take five, where the plan asked for five rows in no
        /// particular order and an ordering of those. Different rows, and nothing anywhere to say so
        /// — which is why the answer has to be the rule's rather than the node's.
        /// </remarks>
        [Fact]
        public void ASortIsNotPushedOntoAPushedRowLimit()
        {
            var best = PlanToAsync("SELECT * FROM (SELECT * FROM products AS c FETCH NEXT 5 ROWS ONLY) AS x ORDER BY x.\"id\"");
            var sql = Render(FindCosmos(best));

            sql.Should().Contain("OFFSET 0 LIMIT 5");
            sql.Should().NotContain("ORDER BY", "the page is taken first, and ordering the container before it takes other rows: " + sql);
            Plan(best).Should().Contain("ClrCursorSort");
        }

        /// <remarks>
        /// WHERE is evaluated before OFFSET/LIMIT, so a predicate cannot join a statement that has
        /// taken its page: it would filter the container and page what survived.
        /// </remarks>
        [Fact]
        public void AFilterIsNotPushedOntoAPushedRowLimit()
        {
            var best = PlanToAsync("SELECT * FROM (SELECT * FROM products AS c ORDER BY c.\"id\" FETCH NEXT 5 ROWS ONLY) AS x WHERE x.\"$.category\" = 'bikes'");

            // As the converter renders it, its projection forced: the page over id is checked as the rows arrive, and a
            // statement whose rows are checked constructs them.
            var sql = Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosConverters.GenerateQuery(FindCosmos(best), best.getCluster().getRexBuilder()).Query.Sql;

            sql.Should().NotContain("WHERE", "the predicate reads the page, not the container: " + sql);
            Plan(best).Should().Contain("ClrCursorFilter");
        }

        /// <remarks>
        /// The service joins before it orders, pages or de-duplicates, so a traversal cannot join a
        /// statement that has done any of them — it would multiply the rows first and restrict after,
        /// where the plan asked for the restricted rows to be multiplied. A projection below is the
        /// pairing that is allowed, and is covered by
        /// <see cref="UnnestOverAHoistedArrayCarriesTheElement"/>.
        /// </remarks>
        [Fact]
        public void AnArrayTraversalIsNotPushedOntoAPagedOrDistinctSubtree()
        {
            var paged = PlanToAsync("SELECT c.\"id\" FROM (SELECT * FROM products AS p ORDER BY p.\"_ts\" FETCH NEXT 5 ROWS ONLY) AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t");

            Plan(paged).Should().NotContain("CosmosUnnest", "the page is taken before the traversal: " + Plan(paged));
            Render(FindCosmos(paged)).Should().Contain("OFFSET 0 LIMIT 5");

            var distinct = PlanToAsync("SELECT c.\"id\" FROM (SELECT DISTINCT p.\"id\", p.\"DOC\" FROM products AS p) AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS t");

            Plan(distinct).Should().NotContain("CosmosUnnest", "the de-duplication happens before the traversal: " + Plan(distinct));
            Render(FindCosmos(distinct)).Should().Contain("SELECT DISTINCT");
        }

        /// <remarks>
        /// ORDER BY RANK is the statement's one ordering and pairs with TOP alone, and the node writes
        /// the whole SELECT itself — so a subtree that has ordered, paged or projected leaves it
        /// nowhere to go, and the three nodes it would have collapsed stay as they are. Each score is
        /// ordered descending, the one direction a rank answers, so that what declines it is the
        /// subtree and not the direction; and the same score over the container itself ranks.
        /// </remarks>
        [Fact]
        public void AnOrderByRankIsNotPushedOntoASubtreeThatHasWrittenItsClauses()
        {
            var bare = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c " +
                "ORDER BY FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");

            Plan(bare).Should().Contain("CosmosRank", "a descending score over the container ranks: " + Plan(bare));

            var paged = PlanToAsync(
                "SELECT y.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM products AS c ORDER BY c.\"id\" FETCH NEXT 20 ROWS ONLY) AS y " +
                "ORDER BY FULLTEXTSCORE(JSON_VALUE(y.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");

            Plan(paged).Should().NotContain("CosmosRank", "the statement has already ordered and paged: " + Plan(paged));

            var distinct = PlanToAsync(
                "SELECT y.\"id\" FROM (SELECT DISTINCT c.\"id\", c.\"DOC\" FROM products AS c) AS y " +
                "ORDER BY FULLTEXTSCORE(JSON_VALUE(y.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");

            Plan(distinct).Should().NotContain("CosmosRank", "the statement has already written its SELECT: " + Plan(distinct));
        }


        // ── A cast to text is sent as the value and rendered on the way back ────

        /// <summary>
        /// A projection whose column is a cast to text pushes, the statement carrying the path.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Which is what a view is made of — and through the document column a view no longer casts
        /// at all: <c>JSON_VALUE</c> is already <c>VARCHAR</c>. A cast written over one anyway
        /// converts nothing and is dropped, leaving the accessor to render as itself.
        /// </para>
        /// <para>
        /// As itself means guarded. <c>JSON_VALUE</c> answers a scalar's text and null for an object
        /// or an array, and <c>IS_PRIMITIVE</c> is that distinction at the service. The text half
        /// rests on the same equivalence it always did: Calcite's cast over a document value is
        /// Java's rendering of the box the reader already builds, so the value is sent as it stands
        /// and rendered as it is read — see <c>CosmosJson.GetText</c> and <c>DESIGN.md</c>, which
        /// keeps the measurement. What changes is that the statement stops carrying whole documents.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACastToTextInAProjectionPushes()
        {
            var best = PlanToAsync("SELECT CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) AS \"n\" FROM products AS c");
            var plan = Plan(best);

            plan.Should().Contain("CosmosProject", "the projection belongs at the service: " + plan);
            plan.Should().NotContain("ClrCursorProject", "and nothing should be left above it: " + plan);

            Render(FindCosmos(best)).Should().Contain("SELECT VALUE { \"n\": (IS_PRIMITIVE(c.name) ? c.name : null) }");
        }

        /// <summary>
        /// A width is a second conversion the reader does not perform, so a cast carrying one stays in
        /// process.
        /// </summary>
        /// <remarks>
        /// Measured against Calcite's own runtime: <c>VARCHAR(3)</c> truncates <c>'bikes'</c> to
        /// <c>'bik'</c> and <c>CHAR(8)</c> pads it to <c>'bikes&#160;&#160;&#160;'</c>. Rendering either as the bare value
        /// would return a different string, so both are refused.
        /// </remarks>
        [Fact]
        public void ACastToTextWithAWidthIsNotRendered()
        {
            Plan(PlanToAsync("SELECT CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR(3)) AS \"n\" FROM products AS c"))
                .Should().Contain("ClrCursorProject");

            Plan(PlanToAsync("SELECT CAST(JSON_VALUE(c.\"DOC\", '$.name') AS CHAR(8)) AS \"n\" FROM products AS c"))
                .Should().Contain("ClrCursorProject");
        }

        /// <remarks>
        /// A cast to a number converts rather than renders — <c>CAST(x AS INTEGER)</c> reads the stored
        /// string <c>"30"</c> as 30 and truncates 30.7 — and nothing the service returns reproduces that.
        /// It stays in process, as it did.
        /// </remarks>
        [Fact]
        public void ACastToANumberInAProjectionIsStillDeclined()
        {
            Plan(PlanToAsync("SELECT CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) AS \"p\" FROM products AS c"))
                .Should().Contain("ClrCursorProject");
        }

        /// <summary>
        /// A rendered column addresses no document path, so a sort on it is not pushed.
        /// </summary>
        /// <remarks>
        /// The whole of what makes the rendering sound. The column carries text and the path carries the
        /// raw value, and the two do not order alike — as text <c>10</c> sorts before <c>9</c>, and
        /// Cosmos orders a boolean before either. Binding it to no path is what makes the sort decline,
        /// exactly as a computed column does.
        ///
        /// Stated <c>NULLS FIRST</c> deliberately: under Calcite's default placement the sort would be
        /// refused on its null placement instead, and the test would pass without saying anything.
        /// </remarks>
        [Fact]
        public void ASortOnARenderedCastColumnIsNotPushed()
        {
            var plan = Plan(PlanToAsync("SELECT c.\"id\", CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) AS \"n\" FROM products AS c ORDER BY 2 NULLS FIRST FETCH NEXT 10 ROWS ONLY"));

            plan.Should().Contain("CosmosProject", "the projection still pushes: " + plan);
            plan.Should().NotContain("CosmosSort", "ordering by the rendering is not ordering by the path: " + plan);
        }

        /// <remarks>
        /// The same for a filter, and for the same reason: <c>= '30'</c> is true of the rendered number
        /// and false at the service.
        /// </remarks>
        [Fact]
        public void AFilterOnARenderedCastColumnIsNotPushed()
        {
            var plan = Plan(PlanToAsync(
                "SELECT * FROM (SELECT CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) AS \"n\" FROM products AS c) WHERE \"n\" = '30'"));

            // What it implies may reach the service -- a stored '30' or a stored 30 -- but the
            // comparison itself stays above the converter, over the column the service projected.
            plan.Should().MatchRegex(@"ClrCursorFilter\(condition=\[=\(.*, '30'\)\]\)", "the predicate reads a rendering, not a path: " + plan);
            plan.Should().NotContain("CosmosFilter(condition=[=(", "and the rendering's comparison is not the statement's: " + plan);
        }

        // ── The cast to text over a SQL/JSON accessor ─────────────────────────────
        //
        // A view over DOC casts a JSON_VALUE. The cast to text is dropped over it: without a RETURNING
        // clause the accessor reads the value as text, which is the rendering the cast over ANY
        // performs, so the argument on TryTextCastOperand carries over.

        [Fact]
        public void ACastToTextOverAJsonAccessorPushesAsAComparison()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = 'bikes'"))
                .Should().Contain("WHERE (c.label = @p0)");
        }

        [Fact]
        public void ACastToTextOverAJsonAccessorToThePartitionKeyConfinesExecution()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.category') AS VARCHAR) = 'bikes'"));

            query.PartitionKeyValues.Should().Equal("bikes");
            query.Sql.Should().Contain("WHERE (c.category = @p0)");
        }

        /// <remarks>
        /// Text a stored number renders as is refused, because the accessor renders the number too.
        /// </remarks>
        [Fact]
        public void ACastAgainstTextANumberRendersAsIsNotTakenOverAJsonAccessor()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = '30'");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        /// <remarks>
        /// A RETURNING clause that converts is a different value under the cast: the number it
        /// declares renders as digits and never as this text, where the path holds whatever the
        /// document says. The cast is not dropped over one.
        /// </remarks>
        [Fact]
        public void ACastToTextOverAConvertingJsonAccessorIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS VARCHAR) = 'bikes'");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        /// <remarks>
        /// JSON_QUERY returns the JSON text of an object or array and nothing for a scalar, so the
        /// cast over it matches no document that stores this text. Not an accessor the cast drops over.
        /// </remarks>
        [Fact]
        public void ACastToTextOverAJsonQueryIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_QUERY(c.\"DOC\", '$.location') AS VARCHAR) = 'bikes'");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        /// <remarks>
        /// A behaviour clause substitutes a value where the path has none, which is a document the
        /// path itself does not match. Refused, whatever the clause says.
        /// </remarks>
        [Fact]
        public void ACastToTextOverAJsonAccessorWithABehaviourClauseIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label' DEFAULT 'bikes' ON EMPTY) AS VARCHAR) = 'bikes'");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        // ── The bare accessor is that cast with nothing written ──────────────────
        //
        // JSON_VALUE without RETURNING is a rendering: SQL:2016 casts the scalar to the returning
        // type, and measured, Calcite keeps a document storing the number 30 for `= '30'`. The path at
        // the service holds the number and does not. So an equality over the bare accessor is held to
        // the literal test the cast form is held to, and behaves like Calcite either way.

        [Fact]
        public void AnEqualityOverAJsonAccessorAgainstUnambiguousTextPushes()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = 'bikes'"))
                .Should().Contain("WHERE (c.label = @p0)");
        }

        /// <remarks>
        /// Declined rather than pushed, and what it implies is pushed instead — see the section on the
        /// alternatives below.
        /// </remarks>
        [Fact]
        public void AnEqualityOverAJsonAccessorAgainstTextANumberRendersAsIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = '30'");

            plan.Should().Throw<java.lang.RuntimeException>();

            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = '30'");

            // Over the accessor's column where the projection is pushed beneath it (#210), and over the
            // document where it is not: either way, Calcite's to make.
            Plan(best).Should().MatchRegex(@"ClrCursorFilter\(condition=\[=\((JSON_VALUE\(\$0, '\$\.label'\)|\$\d+), '30'\)\]\)", "the comparison is Calcite's to make: " + Plan(best));
        }

        /// <remarks>
        /// The accessor renders scalars only, so a literal no scalar renders as — a JSON null comes
        /// back as SQL null, and Calcite's boolean is lowercase — is exact and pushes as it stands.
        /// </remarks>
        [Fact]
        public void AnEqualityOverAJsonAccessorAgainstTextNoScalarRendersAsPushes()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = 'null'"))
                .Should().Contain("WHERE (c.label = @p0)");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = 'TRUE'"))
                .Should().Contain("WHERE (c.label = @p0)");
        }

        // ── What a refused text equality implies ─────────────────────────────────
        //
        // `= '30'` is declined as a translation because Calcite keeps the document storing the number
        // 30, having rendered it, and the service would not. The translator pushed the string or the
        // number as its weakening, which S does not prove exact (the number keeps a fraction whose double
        // is 30, which Azure was not measured returning as 30, and S reads no spelling the service
        // returns of any number), so S sends
        // the path's presence: O7's listed loss 1, until a spelling S proves. RU, never rows. Where the
        // text is what a boolean renders as, the two alternatives are exact, and S sends them whole.

        /// <summary>
        /// A text equality against text an integer renders as sends the alternatives, the string or a number equal to it
        /// (the text-equality alternatives, h09), and is rechecked above: the number keeps a fraction whose double is 30,
        /// which Azure was not measured returning as <c>30</c>. The path's presence S writes beside them is sent too: the
        /// alternatives imply it, but one arm reads the text's cast to <c>DOUBLE</c>, which the facts graph reads coarsely,
        /// and a deletion leans only on what it reads exactly.
        /// </summary>
        [Fact]
        public void ATextEqualityAgainstTextAnIntegerRendersAsSendsTheAlternatives()
        {
            var query = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = '30'")));

            query.Sql.Should().EndWith("WHERE (((c.label = @p0) OR (IS_NUMBER(c.label) AND (c.label = @p1))) AND IS_DEFINED(c.label))", query.Sql);
            query.Parameters.Select(p => p.Value).Should().Equal("30", 30m);
        }

        /// <summary>
        /// One against text a double renders as, or a number past a double, sends the path's presence, S proving no
        /// alternative of it, and is rechecked above.
        /// </summary>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = '1.0E30'")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.label') = '1E+400'")]
        public void ATextEqualityAgainstTextANumberRendersAsSendsThePathsPresence(string comparison)
        {
            var query = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE " + comparison)));

            query.Sql.Should().EndWith("WHERE IS_DEFINED(c.label)", query.Sql);
            query.Parameters.Should().BeEmpty();
        }

        [Fact]
        public void TextABooleanRendersAsPushesTheStringOrTheBoolean()
        {
            var query = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = 'true'")));

            query.Sql.Should().Contain("WHERE ((c.label = @p0) OR (c.label = @p1))");
            query.Parameters.Select(p => p.Value).Should().Equal("true", true);
        }

        /// <remarks>
        /// Calcite renders a boolean in lowercase, so this text matches only the string. The cast
        /// form's literal test is case-insensitive and refuses it, and the rule pushes the string
        /// alone, which is exact.
        /// </remarks>
        [Fact]
        public void TextInTheWrongCasePushesTheStringAlone()
        {
            var query = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = 'TRUE'")));

            query.Sql.Should().Contain("WHERE (c.label = @p0)");
            query.Sql.Should().NotContain(" OR ");
        }

        /// <remarks>
        /// A bracketed literal needs no array branch. <c>JSON_VALUE</c> answers null for an array, so
        /// no stored array matches however the literal looks, and the string comparison is exact. A
        /// cast over the accessor is dropped rather than treated as a second rendering.
        /// </remarks>
        [Fact]
        public void ABracketedLiteralNeedsNoArrayBranch()
        {
            foreach (var sql in new[]
            {
                "SELECT * FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.tags') AS VARCHAR) = '[steel]'",
                "SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.tags') = '[steel]'",
            })
            {
                var query = Query(FindCosmos(PlanToAsync(sql)));

                query.Sql.Should().Contain("WHERE (c.tags = @p0)");
                query.Sql.Should().NotContain("IS_ARRAY");
            }
        }

        /// <remarks>
        /// The alternatives are not the comparison, the number keeping a fraction whose double is 30, which Azure was not
        /// measured returning as <c>30</c>, so the comparison is still made above them. The number's bound is written as the
        /// <c>DOUBLE</c> Calcite compares the cast in, <c>30.0E0</c>.
        /// </remarks>
        [Fact]
        public void TheComparisonStaysAboveTheAlternatives()
        {
            var plan = Plan(PlanToAsync("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = '30'"));

            plan.Should().Contain("ClrCursorFilter(condition=[=(JSON_VALUE($0, '$.label'), '30')])", plan);
            plan.Should().Contain("CosmosFilter(condition=[AND(OR(=(JSON_VALUE($0, '$.label'), '30'), CASE(IS_NUMBER(JSON_VALUE($0, '$.label')), "
                + "=(CAST(JSON_VALUE($0, '$.label')):DOUBLE, 30.0E0), false)), IS_DEFINED(JSON_VALUE($0, '$.label')))])", plan);
        }

        /// <summary>
        /// The alternatives plan under a host that reduces expressions, and push what they pushed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A connection's planner registers <c>FILTER_REDUCE_EXPRESSIONS</c> — Calcite's
        /// <c>RelOptUtil.registerDefaultRules</c> adds it last — and its simplifier reads the
        /// alternatives as it reads any condition. Written over one raw value they compared a string
        /// with a double or a boolean there, the simplifier taking every literal an expression is
        /// compared with to be of one class, and planning threw a <c>ClassCastException</c>. Measured
        /// through a connection — the host's own prepare, against the emulator and offline —
        /// <c>= '30'</c>, <c>= 'true'</c>, the cast form, the view's column and the partition key's cast
        /// form each failed to plan. The split rule's own weakening then read the number and the boolean in
        /// their own type — the accessor re-typed, or the literal boxed as <c>VARIANT</c> where the value is a
        /// column — and went with the rest of it once S wrote the weakenings.
        /// </para>
        /// <para>
        /// Since the switch S writes the family: where the text is what a boolean renders as, the string or the boolean
        /// is exact and sent whole, the host's fold of the equality with <c>TRUE</c> never reached; where an integer
        /// renders as it, the string or a number equal to it, the text-equality alternatives (h09), rechecked above, and
        /// the path's presence S writes beside them, which they imply through the text's cast to <c>DOUBLE</c>, read
        /// coarsely; where a double does, the presence alone; and over a raw column cast to text, whose number and boolean
        /// Calcite casts to null (<c>Calcite.CastOfARawValueToText</c>), the string alone, exact, where the translator sent
        /// the presence. A number binds as the decimal it is, which an attribute cannot hold, so it is compared as a double.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = '30'", "WHERE (((c.label = @p0) OR (IS_NUMBER(c.label) AND (c.label = @p1))) AND IS_DEFINED(c.label))", new object[] { "30", 30d })]
        [InlineData("SELECT * FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = '1.0E30'", "WHERE IS_DEFINED(c.label)", new object[0])]
        [InlineData("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = 'true'", "WHERE ((c.label = @p0) OR (c.label = @p1))", new object[] { "true", true })]
        [InlineData("SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = 'false'", "WHERE ((c.label = @p0) OR (c.label = @p1))", new object[] { "false", false })]
        [InlineData("SELECT p.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.label') AS \"Label\" FROM products AS c) AS p WHERE p.\"Label\" = '30'", "WHERE (((c.label = @p0) OR (IS_NUMBER(c.label) AND (c.label = @p1))) AND IS_DEFINED(c.label))", new object[] { "30", 30d })]
        [InlineData("SELECT * FROM products AS c WHERE CAST(c.\"$.category\" AS VARCHAR) = '30'", "WHERE (c.category = @p0)", new object[] { "30" })]
        [InlineData("SELECT * FROM products AS c WHERE CAST(c.\"$.category\" AS VARCHAR) = 'true'", "WHERE (c.category = @p0)", new object[] { "true" })]
        public void TheAlternativesPlanUnderAHostThatReducesExpressions(string sql, string where, object[] parameters)
        {
            foreach (var hostRewrites in new[] { false, true })
            {
                var query = Query(FindCosmos(PlanToAsync(sql, hostRewrites, reduce: true)));

                query.Sql.Should().EndWith(where, "with host rewrites " + hostRewrites);
                query.Parameters.Select(p => p.Value is decimal d ? (object)(double)d : p.Value).Should().Equal(parameters, "with host rewrites " + hostRewrites);
            }
        }

        /// <remarks>
        /// Against anything but a literal there is no text to reason from: the other side may hold the
        /// text a number renders as, and Calcite would match the number.
        /// </remarks>
        [Fact]
        public void AnEqualityOverAJsonAccessorAgainstAnotherExpressionIsNotTaken()
        {
            var plan = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.label') = c.\"id\"");

            plan.Should().Throw<java.lang.RuntimeException>();
        }

        /// <remarks>
        /// A RETURNING clause is a different cast, with its own argument still to be made; nothing
        /// changes for it here.
        /// </remarks>
        [Fact]
        public void AnEqualityOverAConvertingJsonAccessorStillPushes()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) = 30"))
                .Should().Contain("WHERE (c.price = @p0)");
        }

        /// <summary>
        /// The same cast in a projection is rendered, guarded.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This test used to say the opposite, and the reason it did is the reason for the guard. A
        /// projection has no literal to exclude the cases on, and measured against Calcite's own
        /// runtime <c>JSON_VALUE</c> answers null for an object or an array where the reader would
        /// render one as <c>{x=1}</c> or <c>[x, y]</c> — so the bare path would carry text for a
        /// document the in-process plan carries nothing for. Leaving it in process was the safe
        /// answer to that.
        /// </para>
        /// <para>
        /// The service can state the distinction instead. <c>IS_PRIMITIVE</c> is exactly SQL/JSON's
        /// line — true of a string, a number, a boolean and a JSON null, false of an object, an array
        /// and an absent property — so the rendered column carries nothing for precisely the
        /// documents the function carries nothing for, and the projection pushes.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACastToTextOverAJsonAccessorInAProjectionIsRenderedGuarded()
        {
            var best = PlanToAsync(
                "SELECT CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) AS \"n\" FROM products AS c WHERE CAST(JSON_VALUE(c.\"DOC\", '$.label') AS VARCHAR) = 'bikes'");
            var plan = Plan(best);

            plan.Should().Contain("CosmosProject", "the projection belongs at the service: " + plan);
            plan.Should().NotContain("ClrCursorProject", "and nothing should be left above it: " + plan);

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("(IS_PRIMITIVE(c.name) ? c.name : null)");
            sql.Should().Contain("WHERE (c.label = @p0)");
        }

        /// <summary>
        /// A <c>DISTINCT</c> or a grouping over an accessor read as text, of a path nothing declares,
        /// is computed in process over the guarded column the service still sends.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The service groups the stored value and SQL groups the rendering, and the guard keeps JSON's
        /// types apart where the rendering does not: a stored <c>30</c> and a stored <c>"30"</c> are two
        /// groups at the service and one value, <c>'30'</c>, in SQL. Measured on the emulator (review
        /// probes J1, J2 and J13), the distinct returned <c>'30'</c> twice, the grouping two groups of
        /// one where SQL has one of two, and <c>COUNT(DISTINCT …)</c> counted one more than SQL.
        /// </para>
        /// <para>
        /// This test used to pin that the pushed distinct kept the guard, which it must where it pushes
        /// at all: the distinct rebuilt the select list from the binding, which is the path, and
        /// emitting the path returned a number for a column declared <c>VARCHAR</c> — which the reader
        /// refuses rather than coerces, so the statement failed outright, <em>Expected a JSON string,
        /// got Number</em>, found by the differential oracle. <c>CosmosDeclaredFactPlanningTests</c>
        /// holds the guarded key over a path declared a string, the one place it now pushes. Here the
        /// guard is still the projection's, beneath the aggregate.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("SELECT DISTINCT JSON_VALUE(c.\"DOC\", '$.price') FROM products AS c")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.price'), COUNT(*) FROM products AS c GROUP BY JSON_VALUE(c.\"DOC\", '$.price')")]
        [InlineData("SELECT COUNT(DISTINCT JSON_VALUE(c.\"DOC\", '$.price')) FROM products AS c")]
        public void AGroupingOverATextAccessorOfAnUndeclaredPathStaysAbove(string sql)
        {
            var best = PlanToAsync(sql);
            var plan = Plan(best);

            plan.Should().NotContain("CosmosAggregate", "the service would group what SQL calls one value as two: " + plan);
            Render(FindCosmos(best)).Should().Contain("(IS_PRIMITIVE(c.price) ? c.price : null)", "the column still goes down, guarded");
        }

        /// <summary>
        /// A <c>DISTINCT</c> or a grouping over a typed accessor reaches the service over a path nothing
        /// declares, keyed by the accessor's guard.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The guard is the type's own test, null wherever the column is — an object, an array, an
        /// absent path — so grouping by it puts rows together exactly where SQL does. Before it the key
        /// was <c>IS_DEFINED(p) ? p : null</c>, which grouped an object as itself and sent it back for
        /// the integer the plan declared: measured on the emulator over the differential suite's typed
        /// container, the <c>DISTINCT</c> and the <c>GROUP BY</c> failed the read where SQL answers.
        /// </para>
        /// <para>
        /// A sort over the same column stays above —
        /// <see cref="ASortOverAColumnThatIsNotTheStoredValueStaysAbove"/> — because the service orders
        /// only a path, and the path is not the column; a grouping is given the column's own key.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("SELECT DISTINCT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) FROM products AS c", "SELECT DISTINCT")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER), COUNT(*) FROM products AS c GROUP BY JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER)", "GROUP BY (IS_NUMBER(c.price) ? c.price : null)")]
        public void AGroupingOverATypedAccessorPushesKeyedByItsGuard(string sql, string clause)
        {
            var best = PlanToAsync(sql);
            var plan = Plan(best);

            plan.Should().Contain("CosmosAggregate", "the grouping reaches the service: " + plan);

            var statement = Render(FindCosmos(best));
            statement.Should().Contain(clause, statement);
            statement.Should().Contain("(IS_NUMBER(c.price) ? c.price : null)", "keyed by the guarded accessor: " + statement);
        }

        /// <summary>
        /// A sort keyed by a column that is not the value the service holds at its path — an accessor
        /// read as text over a path nothing declares, a typed accessor over a path nothing declares
        /// its type, a <c>JSON_QUERY</c> fragment, the document, an array — is computed in process,
        /// under the placement the service's own order would honour.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The service orders the path and SQL orders the column. The accessor binds the path beneath
        /// it, and the sort never asked how the column was read, so it pushed <c>ORDER BY c.label</c>
        /// and the service ordered the stored values — by JSON type, numbers by value — where SQL orders
        /// their text. Measured on the emulator over the differential suite's typed container: the
        /// label came back <c>[null, null, 'true', '30', 'bikes', 'huge', 'shoes', null, null]</c>
        /// against SQL's <c>[null ×4, '30', 'bikes', 'huge', 'shoes', 'true']</c>. The fragment, the
        /// document and an array are the same disagreement over objects and arrays, measured too.
        /// </para>
        /// <para>
        /// A typed accessor is the same disagreement over the documents it reads null for: an object
        /// and an array sort after every scalar at the service and read null in the column, so under a
        /// page of three <c>RETURNING INTEGER</c> came back <c>[null, null, 30]</c> where SQL answers
        /// three nulls, and <c>RETURNING BOOLEAN</c> <c>[null, null, true]</c>.
        /// </para>
        /// <para>
        /// An explicit placement, because without one the null placement declines every row here first
        /// and the test would say nothing. <c>CosmosDeclaredFactPlanningTests</c> holds the other side,
        /// a text key over a path declared a string and a typed key over a path declared its type,
        /// which still push.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.name') FROM products AS c ORDER BY 1 NULLS FIRST")]
        [InlineData("SELECT c.\"id\" FROM products AS c ORDER BY JSON_VALUE(c.\"DOC\", '$.name') DESC NULLS LAST")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.name' RETURNING VARCHAR) FROM products AS c ORDER BY 1 NULLS FIRST FETCH NEXT 10 ROWS ONLY")]
        [InlineData("SELECT p.\"n\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') AS \"n\" FROM products AS c) AS p ORDER BY p.\"n\" NULLS FIRST")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) FROM products AS c ORDER BY 1 NULLS FIRST")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) FROM products AS c ORDER BY 1 NULLS FIRST FETCH NEXT 3 ROWS ONLY")]
        [InlineData("SELECT p.\"p\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) AS \"p\" FROM products AS c) AS p ORDER BY p.\"p\" DESC NULLS LAST")]
        [InlineData("SELECT c.\"id\" FROM products AS c ORDER BY JSON_VALUE(c.\"DOC\", '$.price' RETURNING DOUBLE) DESC NULLS LAST OFFSET 2 ROWS")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.flag' RETURNING BOOLEAN) FROM products AS c ORDER BY 1 NULLS FIRST")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) FROM products AS c ORDER BY 1 NULLS FIRST")]
        [InlineData("SELECT JSON_QUERY(c.\"DOC\", '$.metadata') FROM products AS c ORDER BY 1 NULLS FIRST")]
        [InlineData("SELECT c.\"id\" FROM products AS c ORDER BY c.\"DOC\"")]
        [InlineData("SELECT JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) FROM products AS c ORDER BY 1 NULLS FIRST")]
        public void ASortOverAColumnThatIsNotTheStoredValueStaysAbove(string sql)
        {
            var best = PlanToAsync(sql);
            var plan = Plan(best);

            plan.Should().NotContain("CosmosSort", "the service would order the stored values where SQL orders the column: " + plan);
            Render(FindCosmos(best)).Should().NotContain("ORDER BY", plan);
        }

        /// <summary>
        /// A sort keyed by a column that is the stored value whatever the container declares still
        /// reaches the service: the service's own <c>_ts</c>.
        /// </summary>
        /// <remarks>
        /// Typed and bound to a path, as an accessor with a <c>RETURNING</c> is, and asking nothing of
        /// the container: the service states it is there, an integer, and below 2^53, which is all an
        /// order of it needs. Its <c>id</c> is a string the service says nothing of the characters of,
        /// and orders only where they are known — see <see cref="AnIdOrdersOnlyWhereItsCharactersAreKnown"/>.
        /// A <c>RETURNING</c> key pushes where the container declares its type;
        /// <c>CosmosDeclaredFactPlanningTests</c> holds that.
        /// </remarks>
        [Theory]
        [InlineData("SELECT c.\"_ts\" FROM products AS c ORDER BY c.\"_ts\" FETCH NEXT 5 ROWS ONLY", "ORDER BY c._ts ASC OFFSET 0 LIMIT 5")]
        [InlineData("SELECT c.\"id\", c.\"_ts\" FROM products AS c ORDER BY c.\"_ts\" DESC", "ORDER BY c._ts DESC")]
        public void ASortOverAColumnReadAsDeclaredStillPushes(string sql, string clause)
        {
            var best = PlanToAsync(sql);

            Plan(best).Should().Contain("CosmosSort", Plan(best));
            Render(FindCosmos(best)).Should().Contain(clause);
        }

        /// <summary>
        /// An accessor whose <c>RETURNING</c> names an array type is guarded by <c>IS_ARRAY</c>, not
        /// by the text form's <c>IS_PRIMITIVE</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The guard used to be <c>IS_PRIMITIVE</c> for every <c>JSON_VALUE</c> whatever it was typed,
        /// and <c>IS_PRIMITIVE</c> is false of an array: the column answered null for exactly the
        /// documents it was written to read (#119). The same expression as an <c>UNNEST</c> source
        /// resolved to the path and returned the elements, so one spelling meant two things.
        /// </para>
        /// <para>
        /// <c>RETURNING … ARRAY</c> is the only spelling that names an array type — <c>JSON_QUERY</c>
        /// is <c>VARCHAR</c> even <c>WITH ARRAY WRAPPER</c> — so the declared type is what tells the
        /// two apart, and it is the same test the binding records the reading by.
        /// </para>
        /// </remarks>
        /// <summary>
        /// A projection mixing renderable columns with one that is not sends the renderable ones and
        /// keeps only the rest in process.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The case #125 was filed for.</b> A constant timestamp cannot be rendered — Cosmos has no
        /// temporal type and nothing declares which encoding a container uses, so
        /// <c>CosmosRexLiterals.GetLiteralValue</c> refuses one rather than guessing. Before the
        /// split that refusal took the whole projection with it, and the statement became
        /// <c>SELECT VALUE c</c>: every document crossed the wire so that the client could compute a
        /// constant.
        /// </para>
        /// <para>
        /// The timestamp reads nothing from the input, so the pushed half is the array alone and the
        /// document does not travel at all.
        /// </para>
        /// </remarks>
        [Fact]
        public void AProjectionSplitsAroundAnExpressionThatCannotRender()
        {
            var best = PlanToAsync(
                "SELECT CAST('2020-01-01 12:00:00' AS TIMESTAMP) AS \"x\", JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"a\" FROM products AS c");

            var plan = Plan(best);
            plan.Should().Contain("CosmosProject", "the half that renders belongs at the service: " + plan);

            var sql = Render(FindCosmos(best));
            sql.Should().Contain("IS_ARRAY(c.tags)", "which is the array column, guarded as ever: " + sql);
            sql.Should().NotContain("SELECT VALUE c ", "and the document itself should not travel: " + sql);
        }

        /// <summary>
        /// The pushed half carries whatever the residual reads, so a residual over a document path
        /// still finds its operand.
        /// </summary>
        /// <remarks>
        /// A numeric cast of a path cannot render, and this used to send <c>DOC</c> beside the array so
        /// that the cast could be computed above it. It no longer does: the accessor <em>inside</em>
        /// the cast renders, so the scalar is extracted at the service and the cast runs over that.
        /// The document stays where it is, which is the bytes half this split was written for and did
        /// not originally reach.
        /// </remarks>
        [Fact]
        public void TheSplitCarriesWhatTheResidualReads()
        {
            var best = PlanToAsync(
                "SELECT CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING VARCHAR) AS DOUBLE) AS \"x\", JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"a\" FROM products AS c");

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("IS_ARRAY(c.tags)", "the array is evaluated at the service: " + sql);
            sql.Should().Contain("IS_PRIMITIVE(c.n)", "and so is the accessor the cast reads: " + sql);
            sql.Should().NotContain("\": c }", "so the document has no reason to travel: " + sql);
        }

        /// <summary>
        /// A residual expression pushes the part of itself that renders.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The case the split was written for and did not originally reach.</b> The cast converts
        /// where the service would not, so the expression is residual whole; the accessor inside it
        /// renders perfectly well. What used to cross the wire for this column was the document, so
        /// that the cast could read one scalar out of it in process.
        /// </para>
        /// <para>
        /// Nothing about the cast changed — it is still computed above, and still reads what comes
        /// back. What changed is what comes back.
        /// </para>
        /// </remarks>
        [Fact]
        public void AResidualExpressionPushesTheAccessorInsideIt()
        {
            var best = PlanToAsync(
                "SELECT CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING VARCHAR) AS DOUBLE) AS \"x\" FROM products AS c");

            var plan = Plan(best);

            plan.Should().Contain("ClrCursorProject(x=[CAST($0)", "the cast is still the engine's: " + plan);

            Render(FindCosmos(best))
                .Should().Be("SELECT VALUE { \"$f0\": (IS_PRIMITIVE(c.n) ? c.n : null) } FROM products c");
        }

        /// <summary>
        /// The walk stops at the first node that renders rather than descending past it.
        /// </summary>
        /// <remarks>
        /// <b>Maximal, not merely renderable.</b> Both the accessor and the coalesce around it render,
        /// and it is the coalesce that must go down: splitting deeper would push the accessor and leave
        /// the service's own conditional to be evaluated in process over it. One column, and the whole
        /// of what the service was willing to answer.
        /// <para>
        /// Over a scalar <c>RETURNING</c>, whose value is the value. This was written over the text
        /// accessor, whose coalesce no longer renders over a path nothing says holds a string — see
        /// <see cref="ACoalesceOverAnUndeclaredTextAccessorStaysInProcess"/> — which would have made
        /// the accessor the largest part and said nothing about the walk.
        /// </para>
        /// </remarks>
        [Fact]
        public void AFragmentIsTheLargestRenderablePartRatherThanTheFirst()
        {
            var best = PlanToAsync(
                "SELECT CAST(COALESCE(JSON_VALUE(c.\"DOC\", '$.a' RETURNING INTEGER), 0) AS DOUBLE) AS \"x\" FROM products AS c");

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("IS_NUMBER(c.a)) ? (IS_NUMBER(c.a) ? c.a : null) : @p0)",
                "the coalesce goes down whole, not the accessor out of it: " + sql);

            Plan(best).Should().Contain("CAST($0)", "leaving one column for the cast to read: " + Plan(best));
        }

        /// <summary>
        /// An accessor over a column that holds a string, as <c>id</c> does, parses the string: it reads no member of the
        /// document, and is computed in process.
        /// </summary>
        [Fact]
        public void AnAccessorOverAStoredStringReadsNoPath()
        {
            Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"id\", '$.x') = '1'"))).Should().NotContain("WHERE");
            Render(FindCosmos(PlanToAsync("SELECT JSON_VALUE(c.\"id\", '$.x') AS \"x\" FROM products AS c"))).Should().NotContain("c.id.x");
        }

        /// <summary>
        /// Nor does one over an array's element, whose string Calcite parses whatever type the array's elements are read as;
        /// and a <c>JSON_VALUE</c> at the root of a <c>JSON_QUERY</c> is null whatever the path holds, the query being null
        /// over a scalar.
        /// </summary>
        [Theory]
        [InlineData("SELECT c.\"id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS e(v) WHERE JSON_VALUE(e.v, '$.a') = '1'")]
        [InlineData("SELECT c.\"id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS e(v) WHERE JSON_VALUE(e.v, '$') = 'x'")]
        [InlineData("SELECT c.\"id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING ANY ARRAY)) AS e(v) WHERE JSON_VALUE(e.v, '$.a') = '1'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(JSON_QUERY(c.\"DOC\", '$.name'), '$') = 'x'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(JSON_QUERY(c.\"DOC\", '$.name'), '$') IS NOT NULL")]
        public void AnAccessorOverAnElementOrAQuerysRootReadsNoPath(string sql)
        {
            Render(FindCosmos(PlanToAsync(sql))).Should().NotContain("WHERE");
        }

        /// <summary>
        /// A selected <c>VARIANT</c> box over a path read as text is made in process, over the text: the service would hand
        /// back the number stored there, where Calcite boxes the text it renders as. A path declared a string holds the text.
        /// </summary>
        [Fact]
        public void ABoxOverATextIsMadeOverTheText()
        {
            const string Boxed = "SELECT CAST(JSON_VALUE(c.\"DOC\", '$.category') AS VARIANT) AS \"v\" FROM products AS c";

            Plan(PlanToAsync(Boxed)).Should().StartWith("ClrCursorProject(v=[CAST($0):VARIANT])");

            _table = new CosmosTable(AsciiStringProducts);
            Plan(PlanToAsync(Boxed)).Should().NotContain("ClrCursorProject");
        }

        /// <summary>
        /// So is a selected box of a number that is no <c>BIGINT</c>: the column comes back in the box of its JSON kind, a
        /// whole number a <c>BIGINT</c> and any other a <c>DOUBLE</c>, which equals no box of the number's own type.
        /// </summary>
        [Theory]
        [InlineData("CAST(5 AS VARIANT)")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) AS VARIANT)")]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.x' RETURNING DOUBLE) AS VARIANT)")]
        public void ABoxOfANumberIsMadeInProcess(string box)
        {
            Plan(PlanToAsync($"SELECT {box} AS \"v\" FROM products AS c")).Should().StartWith("ClrCursorProject(v=[CAST(");
        }

        /// <summary>
        /// A comparison with a computed number in a box is made in process: Calcite compares the boxes' types, and the
        /// service, sent the number bare, would compare the values alone. Beneath a <c>COALESCE</c> too, whose arm asserts
        /// the box is not null with a cast of its own; and a box of a numeric <c>COALESCE</c>, <c>NULLIF</c> or <c>CASE</c>,
        /// each a computed number, compared with a box or with a column.
        /// </summary>
        [Theory]
        [InlineData("CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) + 1 AS VARIANT) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("CAST(MOD(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER), 3) AS VARIANT) <> CAST(1E0 AS VARIANT)")]
        [InlineData("COALESCE(CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) + 1 AS VARIANT), CAST(0 AS VARIANT)) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("COALESCE(CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) + 1 AS VARIANT), CAST(0 AS VARIANT)) <> CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("CAST(COALESCE(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER), 0) AS VARIANT) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("CAST(NULLIF(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER), 0) AS VARIANT) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("CAST(CASE WHEN c.\"id\" > 'd05' THEN JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) ELSE 0 END AS VARIANT) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        [InlineData("CAST(COALESCE(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER), 0) AS VARIANT) = c.\"$.category\"")]
        [InlineData("COALESCE(CAST(CASE WHEN c.\"id\" > 'd05' THEN JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) ELSE 0 END AS VARIANT), CAST(0 AS VARIANT)) = CAST(CAST(5 AS BIGINT) AS VARIANT)")]
        public void AComparisonWithABoxOfAComputedNumberIsMadeInProcess(string condition)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE {condition}");

            Plan(best).Should().Contain("ClrCursorFilter(condition=[", Render(FindCosmos(best)));
        }

        /// <summary>
        /// A <c>DECIMAL</c> of a scale is made in process where it is selected: the service sends 7.00 back as 7.
        /// </summary>
        [Theory]
        [InlineData("CAST(7 AS DECIMAL(12, 2))")]
        [InlineData("7.50")]
        public void ADecimalOfAScaleIsMadeInProcess(string value)
        {
            var best = PlanToAsync($"SELECT c.\"id\", {value} AS \"v\" FROM products AS c");

            Plan(best).Should().StartWith("ClrCursorProject(", Render(FindCosmos(best)));
        }

        /// <summary>
        /// An array of a <c>DECIMAL</c> of a scale is selected at the service: the array is held as Calcite's
        /// <c>JSON_QUERY</c> holds it, each element as stored, so no scale is lost.
        /// </summary>
        [Fact]
        public void AnArrayOfADecimalOfAScaleIsSelectedAtTheService()
        {
            var best = PlanToCosmos("SELECT JSON_QUERY(c.\"DOC\", '$.tags' RETURNING DECIMAL(10, 2) ARRAY) AS \"t\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"t\": (IS_ARRAY(c.tags) ? c.tags : null) } FROM products c");
        }

        /// <summary>
        /// A type test computed in process reads the document, its body asking it what the path holds: neither a projection's
        /// split nor a projection moved beneath a residual filter hands it a column of its accessor's value.
        /// </summary>
        [Theory]
        [InlineData("SELECT \"IS_OBJECT\"(JSON_QUERY(c.\"DOC\", '$.o')) AS \"b\" FROM products AS c")]
        [InlineData("SELECT JSON_VALUE(c.\"DOC\", '$.name') AS \"n\" FROM products AS c WHERE INITCAP(c.\"id\") = 'A' OR \"IS_NUMBER\"(JSON_VALUE(c.\"DOC\", '$.o'))")]
        public void ATypeTestComputedInProcessReadsTheDocument(string sql)
        {
            Render(FindCosmos(PlanToAsync(sql))).Should().Be("SELECT VALUE c FROM products c");
        }

        /// <summary>
        /// The same sub-expression written twice is one column.
        /// </summary>
        /// <remarks>
        /// Keyed by Calcite's equality, which is the node's operator, operands and type. Worth a test
        /// because the alternative is silent: two identical columns cost a little and read the same, so
        /// nothing would ever fail.
        /// </remarks>
        [Fact]
        public void ASubExpressionWrittenTwiceIsOneColumn()
        {
            var best = PlanToAsync(
                "SELECT CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING VARCHAR) AS DOUBLE) AS \"x\", "
                + "CAST(JSON_VALUE(c.\"DOC\", '$.n' RETURNING VARCHAR) AS INTEGER) AS \"y\" FROM products AS c");

            var sql = Render(FindCosmos(best));

            sql.Should().Be("SELECT VALUE { \"$f0\": (IS_PRIMITIVE(c.n) ? c.n : null) } FROM products c",
                "one accessor, one column, read twice above: " + sql);
        }

        /// <summary>
        /// Two readings of one path are two sub-expressions, and two columns.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The digest prints no type, so the text accessor, <c>RETURNING INTEGER</c> and
        /// <c>RETURNING DECIMAL</c> over <c>$.price</c> all print <c>JSON_VALUE($0, '$.price')</c>. Keyed
        /// by it, the second reading found was the first's column: the text beside the integer failed to
        /// implement, the integer column handed to an expression typed for text, and the decimal beside
        /// the integer read the integer's, so 25 halved answered 12 where Calcite answers 12.5.
        /// </para>
        /// <para>
        /// The decimal reading does not render as a projection, so the document travels for it, as it
        /// does with nothing beside it; what the test holds is that it is not the integer's column. The
        /// double beside the integer never collided — its division renders whole, so it is no fragment —
        /// and is held to keep its two columns. Calcite raises on that statement in process, so there is
        /// no answer to compare it with.
        /// </para>
        /// </remarks>
        [Fact]
        public void TwoReadingsOfOnePathAreTwoColumns()
        {
            var text = PlanToAsync(
                "SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price') || '!', JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 2 FROM products AS c");

            Render(FindCosmos(text)).Should().Be(
                "SELECT VALUE { \"$f0\": c.id, \"$f1\": (IS_PRIMITIVE(c.price) ? c.price : null), \"$f2\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c",
                "the text and the integer are read once each: " + Plan(text));

            var @decimal = PlanToAsync(
                "SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) / 2, JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 2 FROM products AS c");

            Plan(@decimal).Should().Contain("EXPR$1=[/(JSON_VALUE($2, '$.price'), 2)], EXPR$2=[/($1, 2)]",
                "the decimal is read above from the document, and the integer from its column: " + Plan(@decimal));

            var @double = PlanToAsync(
                "SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price' RETURNING DOUBLE) / 2, JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 2 FROM products AS c");

            Render(FindCosmos(@double)).Should().Be(
                "SELECT VALUE { \"$f0\": c.id, \"$f1\": ((IS_NUMBER(c.price) ? c.price : null) / @p0), \"$f2\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c",
                "the double's division and the integer are a column each: " + Plan(@double));
        }

        /// <summary>
        /// A path a residual filter reads as one type is not the column a projection reads it as another.
        /// </summary>
        /// <remarks>
        /// <see cref="Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosProjectResidualRule"/>'s half of <see cref="TwoReadingsOfOnePathAreTwoColumns"/>: the filter's
        /// <c>RETURNING INTEGER</c> was matched by its digest to the text accessor the projection pushes whole, and the
        /// division above read the text column as an integer, which failed to implement. The integer is a reading that
        /// can refuse a value, and the rule carries none for a residual, since under a branch Calcite computes one only
        /// where the branch is taken: the filter reads it from the document the statement selects, under the same
        /// <c>WHERE</c>, and still not from the text's column.
        /// </remarks>
        [Fact]
        public void AResidualFilterReadsItsOwnReadingOfAProjectedPath()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price') FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) / 2 = 12");

            Render(FindCosmos(best)).Should().Be(
                "SELECT VALUE c FROM products c WHERE IS_DEFINED(c.price)",
                "the filter's integer is read from the document: " + Plan(best));

            Plan(best).Should().Contain("ClrCursorFilter(condition=[=(/(JSON_VALUE($0, '$.price'), 2), 12)])", "and the filter reads it there, not from the text: " + Plan(best));
        }

        /// <summary>
        /// A reading a residual filter carries down is a column of its own beside the text the projection pushes of the
        /// same path.
        /// </summary>
        /// <remarks>
        /// What <see cref="AResidualFilterReadsItsOwnReadingOfAProjectedPath"/> held before its integer was no longer
        /// carried: <see cref="Apache.Calcite.Cosmos.Adapter.Rel.Convert.CosmosProjectResidualRule"/> matches each path it
        /// carries to a column the projection pushes whole, and the digest, which prints no type, matched a typed reading
        /// to the text accessor. <c>RETURNING DOUBLE</c> refuses nothing, so it is carried, as a column of its own, and the
        /// filter reads it there.
        /// </remarks>
        [Fact]
        public void AResidualFilterReadsItsOwnCarriedColumnOfAProjectedPath()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.price') FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING DOUBLE) / 2 = 12.5");

            Render(FindCosmos(best)).Should().Be(
                "SELECT VALUE { \"id\": c.id, \"EXPR$1\": (IS_PRIMITIVE(c.price) ? c.price : null), \"$f2\": (IS_NUMBER(c.price) ? c.price : null) } FROM products c WHERE IS_DEFINED(c.price)",
                "the text and the double are a column each: " + Plan(best));

            Plan(best).Should().Contain("ClrCursorFilter(condition=[=(/($2, 2), CAST(12.5:DECIMAL(3, 1)):DOUBLE NOT NULL)])", "and the filter reads the double's, not the text's: " + Plan(best));
        }

        /// <summary>
        /// An expression with nothing renderable inside it still sends what the residual reads.
        /// </summary>
        /// <remarks>
        /// The floor the walk falls back to, and the behaviour the split had before it looked inside
        /// anything: no fragment is found, so the input the residual names is projected for it. Worth
        /// holding because the walk must not lose that — an expression it can do nothing with has to
        /// come out the same way it went in.
        /// </remarks>
        [Fact]
        public void AResidualWithNoRenderablePartStillCarriesItsInputs()
        {
            var best = PlanToAsync(
                "SELECT CAST('2020-01-01 12:00:00' AS TIMESTAMP) AS \"t\", JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"a\" FROM products AS c");

            var plan = Plan(best);

            plan.Should().Contain("CosmosProject", "the half that renders still goes down: " + plan);
            plan.Should().Contain("ClrCursorProject", "and the constant is still computed above: " + plan);
        }

        /// <summary>
        /// A residual that consumes an array reads the array as a pushed column.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>`TODO.md` said this could not work, and it was measured rather than taken on trust.</b>
        /// The entry read: a residual that consumes an array evaluates in process, where Calcite
        /// cannot produce one — the correctness half of #125, left standing where the bytes half was
        /// closed. It was written while the adapter pushed <c>JSON_VALUE(… RETURNING … ARRAY)</c>,
        /// whose in-process answer is null, so lifting a projection into process emptied the column.
        /// </para>
        /// <para>
        /// Two things since have removed it. <c>JSON_QUERY</c>'s array <c>RETURNING</c> does produce an
        /// array in process — measured against Calcite's own runtime — so the fragment goes down as a
        /// real array column and the residual reads a <see cref="java.util.List"/>. And
        /// <c>JSON_VALUE</c>'s is refused in every clause, so the spelling the sentence was about is
        /// not pushed at all, and its null is the engine's own answer rather than a divergence this
        /// introduced.
        /// </para>
        /// <para>
        /// <c>ITEM</c> is the operator here because it has no Cosmos form over an array, which is what
        /// makes the expression residual; <c>CARDINALITY</c> would not do, rendering whole as
        /// <c>ARRAY_LENGTH</c>. What the column is read <em>as</em> is pinned end to end by
        /// <c>CosmosToClrCursorConverterTests.ShouldReadAnArrayReturningJsonQueryAsTheArray</c>;
        /// running the residual over it is not available offline — see
        /// <see href="https://github.com/ikvmnet/calcite-dotnet/issues/155">calcite-dotnet#155</see>.
        /// </para>
        /// </remarks>
        [Fact]
        public void AResidualConsumingAnArrayReadsThePushedColumn()
        {
            var best = PlanToAsync(
                "SELECT (JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY))[1] AS \"n\" FROM products AS c");

            var plan = Plan(best);

            plan.Should().Contain("ClrCursorProject(n=[ITEM($0, 1)])",
                "the operator has no Cosmos form, so it stays: " + plan);

            Render(FindCosmos(best))
                .Should().Be("SELECT VALUE { \"$f0\": (IS_ARRAY(c.tags) ? c.tags : null) } FROM products c");
        }

        /// <summary>
        /// A projection every part of which renders is not split.
        /// </summary>
        /// <remarks>
        /// The rule fires only where both halves are non-empty, so the ordinary case keeps the single
        /// <see cref="CosmosProject"/> the all-or-nothing rule already made. Worth holding because a
        /// split that fired here would add a node and a wrapping projection for nothing.
        /// </remarks>
        [Fact]
        public void AWhollyRenderableProjectionIsNotSplit()
        {
            var best = PlanToAsync(
                "SELECT JSON_VALUE(c.\"DOC\", '$.a' RETURNING VARCHAR) AS \"x\", JSON_QUERY(c.\"DOC\", '$.b' RETURNING VARCHAR ARRAY) AS \"a\" FROM products AS c");

            var plan = Plan(best);

            plan.Should().Contain("CosmosProject", "the projection pushes whole: " + plan);
            plan.Should().NotContain("ClrCursorProject", "with nothing left above it: " + plan);
        }

        /// <summary>
        /// A plain <c>JSON_QUERY</c> is guarded by the complement of the scalar accessor's guard.
        /// </summary>
        /// <remarks>
        /// <c>JSON_VALUE</c> answers for a string, a number, a boolean and a JSON null;
        /// <c>JSON_QUERY</c> answers for an object and an array. <c>IS_OBJECT(p) OR IS_ARRAY(p)</c> is
        /// that line at the service, so the rendered column carries a value for exactly the documents
        /// the function carries one for.
        /// </remarks>
        [Fact]
        public void APlainJsonQueryIsGuardedByIsObjectOrIsArray()
        {
            var best = PlanToCosmos("SELECT JSON_QUERY(c.\"DOC\", '$.o') AS \"q\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"q\": (IS_OBJECT(c.o) OR IS_ARRAY(c.o) ? c.o : null) } FROM products c");
        }

        /// <summary>
        /// A wrapper or a behaviour clause is not the path, so it does not push.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Measured against Calcite's own runtime, <c>WITH UNCONDITIONAL ARRAY WRAPPER</c> over the
        /// string <c>bikes</c> answers <c>["bikes"]</c> and <c>EMPTY OBJECT ON ERROR</c> answers
        /// <c>{}</c> — values built around the path rather than held at it. The accessor test refuses
        /// them for that reason, and the projection is left in process where the engine computes what
        /// it means.
        /// </para>
        /// <para>
        /// The clauses are always present as operands, whether written or not, which is why the plain
        /// form is recognised by what the three symbols say rather than by their absence.
        /// </para>
        /// </remarks>
        [Fact]
        public void AJsonQueryWithAWrapperDoesNotPush()
        {
            var plan = Plan(PlanToAsync("SELECT JSON_QUERY(c.\"DOC\", '$.o' WITH UNCONDITIONAL ARRAY WRAPPER) AS \"q\" FROM products AS c"));

            plan.Should().Contain("ClrCursorProject", "the wrapper form stays in process: " + plan);
            plan.Should().NotContain("CosmosProject", "and nothing of it is pushed: " + plan);
        }

        [Fact]
        public void AnArrayReturningAccessorIsGuardedByIsArray()
        {
            var best = PlanToCosmos("SELECT JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"t\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"t\": (IS_ARRAY(c.tags) ? c.tags : null) } FROM products c");
        }

        /// <summary>
        /// An array <c>RETURNING</c> on <c>JSON_VALUE</c> is refused rather than rendered, because SQL
        /// does not define it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A reversal of #119, and the reasoning changed rather than the measurement.</b> That
        /// change rendered this spelling as the array at the path, on the ground that the engine
        /// answers null and a traversal already reads the elements. But the clause names a
        /// <em>predefined scalar type</em> in SQL, so there is no construct here to be faithful to:
        /// an array <c>RETURNING</c> on this accessor is a spelling Calcite happens to accept, not one
        /// with a meaning to implement.
        /// </para>
        /// <para>
        /// So the column is left in process, where a caller gets what the same query without this
        /// adapter gets — null under the default <c>NULL ON ERROR</c>, and a raw failure under
        /// <c>ERROR ON ERROR</c>. The second cannot be reproduced at the service, and once the first
        /// is conceded it should not be: a pushed answer a plain Calcite query never produces is the
        /// divergence, whichever way it falls.
        /// </para>
        /// <para>
        /// A caller wanting the array writes <c>JSON_QUERY</c>, which SQL permits and Calcite
        /// implements — measured, it answers the array and unnests correctly in process, so it works
        /// whether or not the projection pushes.
        /// </para>
        /// </remarks>
        /// <summary>
        /// An accessor nested in an expression carries the guard it carries alone (#131).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The guard used to be dropped merely by nesting.</b> Measured before this change,
        /// <c>UPPER(JSON_VALUE(DOC, '$.a'))</c> rendered <c>UPPER(c.a)</c> and the concatenation
        /// rendered <c>CONCAT(c.a, @p0)</c> — the bare path in both. <c>JSON_VALUE</c> extracts
        /// scalars, so for a document holding an object at <c>$.a</c> Calcite answers null and the
        /// service was handing the object to the enclosing function instead.
        /// </para>
        /// <para>
        /// The bare accessor was guarded the whole time, which is what made this hard to see: one
        /// spelling of the same column agreed with the engine and the other did not.
        /// </para>
        /// </remarks>
        /// <summary>
        /// #130's own query, whole: the accessor renders, the coalesce renders, and the constant
        /// fallback is computed rather than addressed.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The shape a caller writes for an array column that reads empty.</b> Three separate
        /// refusals stood between this and the service, and each was a different thing: the cast
        /// COALESCE expands to, which converts nothing; the guard an accessor loses by being nested
        /// (#131); and an accessor over a literal document, which resolves to no path because there is
        /// no document column under it.
        /// </para>
        /// <para>
        /// The parameter is the empty array itself, sent as JSON, so what comes back for a document
        /// with nothing at the path is read by the column's own reading as an empty list — which is
        /// what the query asked for and what it answers in process.
        /// </para>
        /// </remarks>
        [Fact]
        public void TheReportedCoalesceToAnEmptyArrayPushesWhole()
        {
            var query = Query(PlanToCosmos(
                "SELECT COALESCE(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY), JSON_QUERY('[]', '$' RETURNING VARCHAR ARRAY)) AS \"a\" FROM products AS c"));

            query.Sql.Should().Be("SELECT VALUE { \"a\": ((IS_DEFINED(c.tags) AND NOT IS_NULL(c.tags) AND IS_ARRAY(c.tags)) ? (IS_ARRAY(c.tags) ? c.tags : null) : @p0) } FROM products c");

            query.Parameters.Should().HaveCount(1);
            query.Parameters[0].Value.Should().BeAssignableTo<System.Collections.Generic.IEnumerable<object?>>()
                .Which.Should().BeEmpty("the fallback is the empty array the constant is");
        }

        /// <summary>
        /// A constant accessor is the value at the path, and the accessor's own shape test decides it.
        /// </summary>
        /// <remarks>
        /// The same line the guard draws at the service, drawn here instead because both operands are
        /// known: a text accessor answers only a primitive, an array <c>RETURNING</c> null over a
        /// scalar. An object and an array holding a number are Calcite's to compute
        /// (<see cref="AConstantTheServiceWouldAnswerOtherwiseOrCannotBindIsComputedInProcess"/>).
        /// A wildcard or a descent is refused, as it is over a document column — one grammar, not two.
        /// </remarks>
        [Fact]
        public void AConstantAccessorIsComputedRatherThanAddressed()
        {
            Query(PlanToCosmos("SELECT JSON_VALUE('{\"v\":3}', '$.v' RETURNING INTEGER) AS \"a\" FROM products AS c"))
                .Parameters.Select(p => p.Value?.ToString()).Should().Equal("3");

            Query(PlanToCosmos("SELECT JSON_QUERY('{\"v\":[\"a\",\"b\"]}', '$.v' RETURNING VARCHAR ARRAY) AS \"a\" FROM products AS c"))
                .Parameters.Should().ContainSingle().Which.Value.Should().BeAssignableTo<System.Collections.Generic.IEnumerable<object?>>()
                .Which.Should().Equal("a", "b");

            // A scalar is not an array, so the array accessor answers null -- written out rather than
            // parameterised, there being no value to bind.
            Render(PlanToCosmos("SELECT JSON_QUERY('{\"v\":3}', '$.v' RETURNING INTEGER ARRAY) AS \"a\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"a\": null } FROM products c");

            // And an object is not a scalar, so the text accessor answers null.
            Render(PlanToCosmos("SELECT JSON_VALUE('{\"v\":{}}', '$.v' RETURNING VARCHAR) AS \"a\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"a\": null } FROM products c");
        }

        /// <summary>
        /// A constant the service would hand back otherwise than Calcite holds it, or that cannot be bound, is computed in
        /// process, and nothing of it is sent.
        /// </summary>
        /// <remarks>
        /// An array holding a number, whose spelling no binding carries; an object read as an array, which Calcite fails on
        /// and null would answer; and text or a member's name holding a lone surrogate, which no UTF-8 request carries.
        /// </remarks>
        [Theory]
        [InlineData(@"JSON_QUERY('{""v"":[1,2]}', '$.v' RETURNING INTEGER ARRAY)")]
        [InlineData(@"JSON_QUERY('[1.0]', '$' RETURNING VARCHAR ARRAY)")]
        [InlineData(@"JSON_QUERY('[{""a"":1}]', '$' RETURNING VARCHAR ARRAY)")]
        [InlineData(@"JSON_QUERY('{""a"":1}', '$' RETURNING VARCHAR ARRAY)")]
        [InlineData(@"JSON_QUERY('[""\ud800""]', '$' RETURNING VARCHAR ARRAY)")]
        [InlineData(@"JSON_QUERY('[{""\ud800"":""a""}]', '$' RETURNING VARCHAR ARRAY)")]
        [InlineData(@"JSON_VALUE('{""v"":""\ud800""}', '$.v')")]
        [InlineData(@"JSON_VALUE('{""v"":""a"",""\ud800"":1}', '$.v')")]
        public void AConstantTheServiceWouldAnswerOtherwiseOrCannotBindIsComputedInProcess(string constant)
        {
            var best = PlanToAsync($"SELECT {constant} AS \"a\" FROM products AS c");

            Plan(best).Should().Contain("JSON_", "Calcite computes the constant: " + Plan(best));
            Query(FindCosmos(best)).Parameters.Should().BeEmpty("nothing of the constant is sent: " + Render(FindCosmos(best)));
            Render(FindCosmos(best)).Should().NotContain("null", "nor is a null written for it");
        }

        /// <summary>
        /// A <c>COALESCE</c> over a text accessor stays in process where nothing says the path holds a
        /// string, and the accessor beneath it is what goes down.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Nothing about <c>COALESCE</c> was unrenderable (#130).</b> The validator expands
        /// <c>COALESCE(x, y)</c> to <c>CASE(IS NOT NULL(x), CAST(x):T NOT NULL, y)</c> before a
        /// <c>RexCall</c> exists, every piece of which renders, and the cast converts nothing: Calcite
        /// writes it to assert what the null test just proved. That is still so, and the array
        /// coalesce below and the one over a scalar <c>RETURNING</c> push whole.
        /// </para>
        /// <para>
        /// <b>What the text accessor's coalesce answers is the trouble.</b> Its branch hands the value
        /// on as the column, and the column is text: the accessor renders a stored number or boolean
        /// as text, and the service sends the number or the boolean. Measured against the emulator
        /// over the typed container, the read failed at the stored <c>true</c>, where Calcite answers
        /// <c>'true'</c>. Over a declared string the branch is the value and the coalesce pushes — see
        /// <c>CosmosDeclaredFactPlanningTests</c>, which pins the null test it takes.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACoalesceOverAnUndeclaredTextAccessorStaysInProcess()
        {
            var best = PlanToAsync("SELECT COALESCE(JSON_VALUE(c.\"DOC\", '$.a' RETURNING VARCHAR), 'x') AS \"a\" FROM products AS c");

            Plan(best).Should().Contain("CASE(", "the coalesce is Calcite's: " + Plan(best));
            Render(FindCosmos(best)).Should().Contain("(IS_PRIMITIVE(c.a) ? c.a : null)", "and the accessor is the service's");
        }

        /// <summary>
        /// The same over array columns, which is the shape #130 was reported from.
        /// </summary>
        /// <remarks>
        /// The reporter models an array column that reads as an empty collection where the document
        /// has none. Both operands here address a path, so both render; a fallback that is a
        /// <em>constant</em> — their <c>JSON_QUERY('[]', '$')</c> — addresses none and is a separate
        /// question, which <c>TODO.md</c> carries.
        /// </remarks>
        [Fact]
        public void ACoalesceOverArrayAccessorsPushes()
        {
            Render(PlanToCosmos("SELECT COALESCE(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY), JSON_QUERY(c.\"DOC\", '$.other' RETURNING VARCHAR ARRAY)) AS \"a\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"a\": ((IS_DEFINED(c.tags) AND NOT IS_NULL(c.tags) AND IS_ARRAY(c.tags)) ? (IS_ARRAY(c.tags) ? c.tags : null) : (IS_ARRAY(c.other) ? c.other : null)) } FROM products c");
        }

        /// <summary>
        /// A scalar <c>RETURNING</c> carries its type's guard into the coalesce, as it carries it alone.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The third guarded form beside the two above — see
        /// <see cref="AScalarReturningAccessorIsGuardedByItsTypesTest"/>. It used to be the bare path, on
        /// the reading that a document of the wrong type fails the read either way, and here that
        /// reading was furthest from true: over an object at <c>$.n</c> Calcite's accessor answers null
        /// and the coalesce answers <c>0</c>, where the bare path handed the object to the reader as
        /// the integer the plan declared. Guarded, the object is null at the service too and the
        /// fallback is taken.
        /// </para>
        /// <para>
        /// The null test decides which branch is taken, and reads the same null set from the same
        /// place as the guard. The accessor is null wherever the value is not of the type it names — an
        /// object, which Calcite answers null for, and another scalar, which SQL:2016 answers null for
        /// and Calcite raises over — so the test is over the path and the type's test, as the array
        /// form's above is over the path and <c>IS_ARRAY</c>.
        /// </para>
        /// </remarks>
        [Fact]
        public void ACoalesceOverAScalarReturningReadsThroughItsGuard()
        {
            Render(PlanToCosmos("SELECT COALESCE(JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER), 0) AS \"a\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"a\": ((IS_DEFINED(c.n) AND NOT IS_NULL(c.n) AND IS_NUMBER(c.n)) ? (IS_NUMBER(c.n) ? c.n : null) : @p0) } FROM products c");
        }

        /// <summary>
        /// A query written against the shared full text vocabulary pushes, and renders as the service's
        /// own spelling.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The half the translator tests cannot answer.</b> That <c>CLR_FT_CONTAINS</c> renders as
        /// <c>FULLTEXTCONTAINS</c> is one thing; that a caller can <em>write</em> it in SQL and have it
        /// resolve is another, and it is the whole point of merging the declarations into the schema's
        /// own rather than expecting a host to chain a table.
        /// </para>
        /// <para>
        /// One route, not two. Chaining the package's operator table as well would leave two candidates
        /// for one name and break an <c>ARRAY</c> column, which the package's README records against
        /// <c>SqlUtil.lookupSubjectRoutines</c>.
        /// </para>
        /// </remarks>
        [Fact]
        public void TheSharedVocabularyResolvesAndPushes()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CLR_FT_CONTAINS(JSON_VALUE(c.\"DOC\", '$.name'), 'steel')"))
                .Should().Be("SELECT VALUE { \"id\": c.id } FROM products c WHERE FULLTEXTCONTAINS(c.name, @p0)");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE CLR_FT_CONTAINS_ANY(JSON_VALUE(c.\"DOC\", '$.name'), 'steel', 'frame')"))
                .Should().Contain("FULLTEXTCONTAINSANY(c.name, @p0, @p1)");
        }

        /// <summary>
        /// The shared score reaches the rank clause the same way the service's own does.
        /// </summary>
        /// <remarks>
        /// <c>CosmosRankRule</c> matches on <c>IsScoringFunction</c>, which is a test on the call's
        /// <em>name</em> — so teaching it the shared spellings was one line, and the three-node shape
        /// it collapses is unchanged.
        /// </remarks>
        [Fact]
        public void TheSharedScoreReachesTheRankClause()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c ORDER BY CLR_FT_SCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') DESC");

            Plan(best).Should().Contain("CosmosRank", "the rule reads the name, not the operator: " + Plan(best));

            Render(best).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c ORDER BY RANK FULLTEXTSCORE(c.name, @p0)");
        }

        /// <summary>
        /// A shared predicate beside one that cannot render pushes what it can.
        /// </summary>
        /// <remarks>
        /// The filter split treats a full text call as it treats anything else that renders: the
        /// conjunct goes to the service and the rest is rechecked above. Dropping a conjunct only ever
        /// weakens, so the service discards nothing the whole predicate would have kept.
        /// </remarks>
        [Fact]
        public void ASharedPredicateBesideAResidualStillPushes()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE CLR_FT_CONTAINS(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') AND INITCAP(c.\"id\") = 'X'");

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("FULLTEXTCONTAINS(c.name, @p0)", "the half the service can answer goes down: " + sql);
            Plan(best).Should().Contain("INITCAP", "and the half it cannot is rechecked above: " + Plan(best));
        }

        /// <summary>
        /// A prefix term takes the whole predicate out of the statement, rather than approximating one.
        /// </summary>
        /// <remarks>
        /// <c>CLR_FT_PREFIX</c> is the one thing in the shared vocabulary Cosmos has no form for. The
        /// call is declined, and because a full text function has no in-process body the query then
        /// fails with a sentence saying so rather than answering a different question — which is what
        /// rendering <c>STARTSWITH</c> over the same property would have been.
        /// </remarks>
        [Fact]
        public void APrefixTermIsNotPushed()
        {
            var plan = Plan(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE CLR_FT_CONTAINS(JSON_VALUE(c.\"DOC\", '$.name'), CLR_FT_PREFIX('mount'))"));

            plan.Should().Contain("ClrCursorFilter", "the service has no prefix term: " + plan);
            plan.Should().NotContain("CosmosFilter(condition=[CLR_FT_CONTAINS", "and nothing of it is rendered: " + plan);
        }

        /// <summary>
        /// An accessor nested in an expression carries the guard it carries alone (#131), where what
        /// encloses it reads it as a rendering.
        /// </summary>
        /// <remarks>
        /// A comparison is such a reader: it decides which documents the rendering matches, and over
        /// unambiguous text the guarded value matches the same ones. A string function is not — see
        /// <see cref="AStringFunctionOverAnUndeclaredAccessorStaysInProcess"/>.
        /// </remarks>
        [Fact]
        public void ANestedAccessorCarriesItsGuard()
        {
            Render(PlanToCosmos("SELECT CASE WHEN JSON_VALUE(c.\"DOC\", '$.a') = 'x' THEN 1 ELSE 0 END AS \"a\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"a\": (((IS_PRIMITIVE(c.a) ? c.a : null) = @p0) ? @p1 : @p2) } FROM products c");
        }

        /// <summary>
        /// A string function over an accessor stays in process where nothing says the path holds a
        /// string, and the accessor beneath it is what goes down.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This test used to pin <c>UPPER((IS_PRIMITIVE(c.a) ? c.a : null))</c> as the rendering, and
        /// the guard is right about what it is about: an object and an array, which the accessor
        /// answers null for. It says nothing about a number or a boolean, which the accessor renders
        /// as text and the service hands to <c>UPPER</c> as themselves. Measured against the emulator,
        /// <c>UPPER(label)</c> and <c>label || '!'</c> projected null for the stored 30 and the stored
        /// <c>true</c>, where Calcite projects <c>30</c>, <c>TRUE</c>, <c>30!</c> and <c>true!</c>.
        /// </para>
        /// <para>
        /// Over a path declared a string the function pushes, being the same function of the same
        /// text at both ends — see <c>CosmosDeclaredFactPlanningTests</c>.
        /// </para>
        /// </remarks>
        [Fact]
        public void AStringFunctionOverAnUndeclaredAccessorStaysInProcess()
        {
            foreach (var sql in new[]
            {
                "SELECT UPPER(JSON_VALUE(c.\"DOC\", '$.a' RETURNING VARCHAR)) AS \"a\" FROM products AS c",
                "SELECT JSON_VALUE(c.\"DOC\", '$.a' RETURNING VARCHAR) || 'x' AS \"a\" FROM products AS c",
            })
            {
                var best = PlanToAsync(sql);
                var rendered = Render(FindCosmos(best));

                rendered.Should().Contain("(IS_PRIMITIVE(c.a) ? c.a : null)", "the accessor goes down: " + rendered);
                rendered.Should().NotContain("UPPER").And.NotContain("CONCAT", "and the function is Calcite's: " + rendered);
            }
        }

        /// <summary>
        /// The array accessor carries its own guard nested, which is the half that would have been a
        /// cast failure rather than a wrong value.
        /// </summary>
        /// <remarks>
        /// Bare, an object at the path reaches a column the plan typed a list and the read throws —
        /// #129 by another route. <c>IS_ARRAY</c> is the same guard
        /// <see cref="AnArrayReturningAccessorIsGuardedByIsArray"/> holds at the top level.
        /// </remarks>
        [Fact]
        public void ANestedArrayAccessorCarriesTheArrayGuard()
        {
            Render(PlanToCosmos("SELECT CASE WHEN c.\"id\" = '1' THEN JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) ELSE JSON_QUERY(c.\"DOC\", '$.other' RETURNING VARCHAR ARRAY) END AS \"a\" FROM products AS c"))
                .Should().Contain("(IS_ARRAY(c.tags) ? c.tags : null)")
                .And.Contain("(IS_ARRAY(c.other) ? c.other : null)");
        }

        /// <summary>
        /// A plain <c>JSON_QUERY</c> nested in an expression is not rendered in place — it is lifted
        /// out into a column of its own.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The refusal stands and the expression pushes anyway, which is the point of a fragment.</b>
        /// Rendered <em>in place</em>, this accessor is wrong at any guard: its column is the fragment
        /// as text, which <see cref="CosmosReading.JsonText"/> produces on the way back and the service
        /// cannot produce at all, so <c>UPPER</c> would run over the object where Calcite runs over the
        /// text.
        /// </para>
        /// <para>
        /// Lifted out, there <em>is</em> a reading: the accessor becomes a column with its own, the text
        /// arrives as Calcite would have computed it, and <c>UPPER</c> runs above over exactly that. So
        /// the split does not weaken the refusal — it supplies the one thing the refusal said was
        /// missing.
        /// </para>
        /// </remarks>
        [Fact]
        public void ANestedJsonQueryIsLiftedOutRatherThanRenderedInPlace()
        {
            var best = PlanToAsync("SELECT UPPER(JSON_QUERY(c.\"DOC\", '$.o')) AS \"a\" FROM products AS c");
            var plan = Plan(best);

            plan.Should().Contain("ClrCursorProject(a=[UPPER(", "the text operator stays with the engine: " + plan);

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("IS_OBJECT(c.o) OR IS_ARRAY(c.o)", "and the accessor goes down as its own column: " + sql);
            sql.Should().NotContain("UPPER", "which is not the same as rendering it in place: " + sql);
        }

        [Fact]
        public void AnArrayReturningOnJsonValueIsNotPushed()
        {
            var plan = Plan(PlanToAsync("SELECT JSON_VALUE(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"t\" FROM products AS c"));

            plan.Should().Contain("ClrCursorProject", "the engine decides this one: " + plan);
            plan.Should().NotContain("CosmosProject", "and nothing of it is rendered: " + plan);
        }

        /// <summary>
        /// The same spelling is refused as a traversal source, and refusing it there is what makes the
        /// refusal mean anything.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>The first version of this reversal declined the column and left this pushing</b>, which
        /// moved the divergence rather than removing it. In process the accessor answers null and
        /// <c>UNNEST</c> of a null array yields <em>no rows</em> —
        /// <c>CalciteJsonValueArrayMeasurementTests.NeitherUnnestNorCardinalityFindsAnything</c> pins
        /// that — so a pushed <c>JOIN t0 IN c.tags</c> would answer rows where the same query without
        /// this adapter answers none.
        /// </para>
        /// <para>
        /// So the refusal lives in <c>IsJsonAccessor</c>, the one gate a projection, a filter, a
        /// partition key and a traversal all go through: the spelling addresses no path in any clause.
        /// One expression, one meaning, which is what #119 was filed about.
        /// </para>
        /// <para>
        /// The cost is named rather than hidden: a caller who wrote this and got rows will now get
        /// none, because that is what the statement means. <c>JSON_QUERY</c> is the spelling that
        /// keeps the rows, and <see cref="AProjectedArrayAddressesTheSamePathATraversalDoes"/> holds
        /// it to the same path.
        /// </para>
        /// </remarks>
        [Fact]
        public void AnArrayReturningOnJsonValueIsNotTraversedEither()
        {
            var plan = Plan(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c, UNNEST(JSON_VALUE(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t"));

            plan.Should().NotContain("CosmosUnnest", "the spelling addresses no path, so there is no traversal to render: " + plan);
        }

        /// <summary>
        /// The array a projection reads is the array a traversal traverses.
        /// </summary>
        /// <remarks>
        /// One path, one spelling, and after #119 one meaning. The traversal names the path bare
        /// because <c>JOIN … IN</c> iterates it; the projection guards it because a column has to
        /// answer something for a document whose path holds no array. Both address <c>c.tags</c>.
        /// </remarks>
        [Fact]
        public void AProjectedArrayAddressesTheSamePathATraversalDoes()
        {
            var projected = Render(PlanToCosmos(
                "SELECT JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY) AS \"t\" FROM products AS c"));

            var traversed = Render(PlanToCosmos(
                "SELECT c.\"id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS t"));

            projected.Should().Contain("c.tags");
            traversed.Should().Contain("IN c.tags");
        }

        /// <summary>
        /// A <c>JSON_VALUE</c> carrying a behaviour clause is not projected as the path.
        /// </summary>
        /// <remarks>
        /// <para>
        /// It was: the accessor was taken whatever followed the path, and
        /// <c>DEFAULT 'none' ON ERROR</c> became <c>(IS_PRIMITIVE(c.flag) ? c.flag : null)</c> — null
        /// for a document with no <c>flag</c>, where the engine answers <c>'none'</c>. A wrong answer,
        /// not a missed pushdown.
        /// </para>
        /// <para>
        /// Refused rather than rendered with the default, because which documents a clause answers
        /// for is a table over the clause, the path's mode and the JSON type found, and it is not the
        /// standard's — <c>CalciteJsonValueMeasurementTests.JsonValueBehaviourClausesFollowThePathModeNotTheStandardsReading</c>
        /// pins it. <c>ERROR ON ERROR</c> raises, which nothing pushed reproduces.
        /// </para>
        /// </remarks>
        [Fact]
        public void AJsonValueBehaviourClauseIsNotProjectedAsThePath()
        {
            foreach (var clause in new[] { "DEFAULT 'none' ON EMPTY", "DEFAULT 'none' ON ERROR", "ERROR ON ERROR", "NULL ON EMPTY ERROR ON ERROR", "RETURNING INTEGER DEFAULT 0 ON EMPTY" })
            {
                var best = PlanToAsync($"SELECT JSON_VALUE(c.\"DOC\", '$.flag' {clause}) AS \"f\" FROM products AS c");
                var plan = Plan(best);

                plan.Should().Contain("ClrCursorProject", $"the engine decides {clause}: " + plan);
                Render(FindCosmos(best)).Should().NotContain("c.flag", $"and nothing of {clause} is rendered");
            }
        }

        /// <summary>
        /// The defaults written down are the plain accessor, and are rendered as it is.
        /// </summary>
        /// <remarks>
        /// The validator keeps them as symbols — <c>FLAG(NULL), FLAG(ON EMPTY)</c> — so the call has
        /// more operands than the bare one; it is what the clauses say that decides, not how many there
        /// are.
        /// </remarks>
        [Fact]
        public void TheDefaultBehaviourClausesWrittenDownAreThePlainAccessor()
        {
            const string Expected = "SELECT VALUE { \"f\": (IS_PRIMITIVE(c.flag) ? c.flag : null) } FROM products c";

            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.flag') AS \"f\" FROM products AS c")).Should().Be(Expected);
            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.flag' NULL ON EMPTY) AS \"f\" FROM products AS c")).Should().Be(Expected);
            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.flag' NULL ON EMPTY NULL ON ERROR) AS \"f\" FROM products AS c")).Should().Be(Expected);
        }

        /// <summary>
        /// A view's column carrying a behaviour clause binds to no path, so an operator over it is not
        /// pushed against one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The other half of the projection's refusal, and the one the projection's test does not see.
        /// The column used to bind to <c>c.flag</c> read as text, and a filter above it was then held
        /// to the tests a plain accessor's column is: <c>= 'none'</c> is unambiguous text, so it
        /// pushed whole as <c>c.flag = 'none'</c> — losing every document without a <c>flag</c>, which
        /// is precisely the document the clause answers <c>'none'</c> for. The comment on
        /// <c>IsUnambiguousTextEquality</c> had said as much: a field bound to one carried no clause
        /// to inspect.
        /// </para>
        /// <para>
        /// Under a host's rewrites too, where the filter is transposed below the projection with the
        /// accessor inlined, and must decline there in its own spelling.
        /// </para>
        /// </remarks>
        [Fact]
        public void AFilterOverAViewsBehaviourClauseColumnIsNotPushedAgainstThePath()
        {
            const string Defaulted = "(SELECT c.\"id\" AS \"Id\", JSON_VALUE(c.\"DOC\", '$.flag' DEFAULT 'none' ON ERROR) AS \"Flag\" FROM products AS c) AS p";

            foreach (var hostRewrites in new[] { false, true })
            {
                foreach (var predicate in new[] { "p.\"Flag\" = 'none'", "p.\"Flag\" LIKE 'no%'", "p.\"Flag\" IS NULL" })
                {
                    var best = PlanToAsync($"SELECT p.\"Id\" FROM {Defaulted} WHERE {predicate}", hostRewrites);
                    var plan = Plan(best);

                    plan.Should().Contain("ClrCursorFilter", $"{predicate} is the engine's to decide, with host rewrites {hostRewrites}: " + plan);
                    Render(FindCosmos(best)).Should().NotContain("c.flag", $"and {predicate} pushes nothing against the path, with host rewrites {hostRewrites}");
                }
            }
        }

        /// <summary>
        /// A <c>RETURNING</c> that names a scalar type is rendered through its type's test and read as
        /// that type.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The text guard applied to these once, and it carried a second reading with it: the column
        /// was read back as text into a plan that had declared a number, which the row builder then
        /// could not hand over — <em>Unable to cast System.String to java.lang.Integer</em>. The same
        /// one-line mistake as the array case, and it went with it.
        /// </para>
        /// <para>
        /// Then bare, on the reading that <c>RETURNING</c> asserts, so that a document contradicting
        /// the clause fails the read as it fails Calcite. It does not, for an object or an array:
        /// Calcite's accessor answers null for both under the default <c>NULL ON ERROR</c>
        /// (<c>CalciteJsonValueMeasurementTests</c>), and the bare path handed them to the reader,
        /// which refused them — measured on the emulator over the differential suite's typed
        /// container, where a projection, a grouping, a <c>DISTINCT</c> and a <c>COUNT</c> over such a
        /// path failed while the query answered. So the guard is the type's own test, the line the
        /// accessor draws; a scalar of another type reads null too, which is SQL:2016's answer where
        /// Calcite raises (ikvmnet/calcite-dotnet#120).
        /// </para>
        /// <para>
        /// <c>DECIMAL</c> is not among them: it parses a stored string spelling a number, so no type
        /// test is where it answers, and it addresses no path at all — see
        /// <see cref="NothingElseOverADecimalReturningIsPushed"/>.
        /// </para>
        /// </remarks>
        [Fact]
        public void AScalarReturningAccessorIsGuardedByItsTypesTest()
        {
            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.n' RETURNING INTEGER) AS \"n\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"n\": (IS_NUMBER(c.n) ? c.n : null) } FROM products c");

            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.n' RETURNING DOUBLE) AS \"n\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"n\": (IS_NUMBER(c.n) ? c.n : null) } FROM products c");

            Render(PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.b' RETURNING BOOLEAN) AS \"b\" FROM products AS c"))
                .Should().Be("SELECT VALUE { \"b\": (IS_BOOL(c.b) ? c.b : null) } FROM products c");
        }

        /// <summary>
        /// A negated conjunction implies nothing about the paths inside it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The split rule pushes a restriction the predicate implies and rechecks the predicate
        /// above, which is sound while the restriction is genuinely implied. Definedness is implied
        /// by a bare comparison, negated or not — an absent property makes the comparison undefined
        /// and <c>NOT undefined</c> is not true either. It is not implied by a negated
        /// <em>conjunction</em>: where the other conjunct is false the conjunction is false whatever
        /// the second says, so the negation is <b>true</b> and a document missing the path belongs in
        /// the answer.
        /// </para>
        /// <para>
        /// Measured as a wrong answer rather than reasoned into. The differential oracle returned
        /// five rows where the pushdown returned three; nothing offline could see it, the plan being
        /// well formed and the rows being what disagreed.
        /// </para>
        /// <para>
        /// S weakens the conjunction at its negated position, to the negation of where it may be other than false: a
        /// bike, or a category that is null or absent, beside a price that is a number above 50 or absent. So a document
        /// with no price, or no bike, passes. Since the switch (h15) the price is the guarded pair's, where it was its
        /// absence alone, and the category's guard is written once, where the translator's guard was written around it
        /// again: tighter. Since h15b the category's null test is written over its accessor re-typed <c>ANY</c>, read back
        /// first (a respelling).
        /// </para>
        /// </remarks>
        [Fact]
        public void ANegatedConjunctionPushesNoDefinednessRestriction()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE NOT (c.\"$.category\" = 'bikes' AND CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) > 50)");

            Render(FindCosmos(best)).Should().EndWith("WHERE (NOT ((IS_NULL(c.category) OR (c.category = @p0) OR NOT IS_DEFINED(c.category)) "
                + "AND ((IS_NUMBER(c.price) AND (c.price > @p1)) OR NOT IS_DEFINED(c.price))))", "a document with no price passes the negated conjunction's weakening");
        }

        /// <summary>
        /// A negated comparison still does, which is the case the rule measured.
        /// </summary>
        [Fact]
        public void ANegatedComparisonStillPushesItsDefinedness()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE NOT (CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) > 50)");

            Render(FindCosmos(best)).Should().Contain("IS_DEFINED(c.price)");
        }

        /// <summary>
        /// A <c>CASE</c> condition under a <c>NOT</c> is written in the positive position.
        /// </summary>
        /// <remarks>
        /// The condition selects an arm, and both SQL and the service take the next arm for a condition
        /// that is not true, so it has to be true exactly where SQL's is, whatever encloses the
        /// <c>CASE</c>. It was written in the position of the <c>NOT</c> above it, the inequality
        /// unguarded and so true over the null category: the then arm was taken where SQL takes the
        /// else, and measured against the emulator the document was kept. The arms stay in the
        /// <c>NOT</c>'s position, which is where their value is negated. The id is the service's, never null or absent,
        /// so since the switch (h15) each arm's equality is written alone, where the translator wrote its null guard
        /// beside it: a respelling.
        /// </remarks>
        [Fact]
        public void ACaseConditionUnderANegationIsWrittenPositively()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE NOT (CASE WHEN c.\"$.category\" <> 'bikes' THEN c.\"id\" = '1' ELSE c.\"id\" = '6' END)"))
                .Should().EndWith("WHERE (NOT ((IS_DEFINED(c.category) AND NOT IS_NULL(c.category) AND (c.category != @p0)) ? (c.id = @p1) : (c.id = @p2)))");
        }

        /// <summary>
        /// A <c>CASE</c> implies nothing about the paths inside it either.
        /// </summary>
        /// <remarks>
        /// Its else arm answers where the condition's path is absent, so the predicate can be true
        /// with every path it reads missing. Measured against the emulator, this was weakened to
        /// <c>IS_DEFINED(c.category) AND IS_DEFINED(c.name)</c>, and the document with no category —
        /// whose <c>CASE</c> is <c>'z'</c> — was lost. A <c>CASE</c> now observes absence, as the
        /// null tests do.
        /// </remarks>
        [Fact]
        public void ACasePushesNoDefinednessRestriction()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE (CASE WHEN c.\"$.category\" = 'bikes' THEN INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) ELSE 'z' END) = 'z'");

            var cosmos = FindCosmos(best);
            var sql = cosmos is null ? "" : Render(cosmos);

            sql.Should().NotContain("IS_DEFINED", "a CASE implies no path is defined: " + sql);
        }

        /// <summary>
        /// A comparison that needs a guard declines over a <c>COALESCE</c>, whose value does not follow
        /// its path into unknown.
        /// </summary>
        /// <remarks>
        /// Measured over the typed container, <c>NOT (COALESCE(label, 'none') = 'x')</c> and
        /// <c>COALESCE(label, 'none') &lt;&gt; 'x'</c> each lost the null label and the absent one: the
        /// guard tested <c>label</c>, and the coalesce is <c>'none'</c> there, which SQL compares.
        /// </remarks>
        [Fact]
        public void AGuardedComparisonOverACoalesceStaysInProcess()
        {
            Plan(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE NOT (COALESCE(JSON_VALUE(c.\"DOC\", '$.name'), 'none') = 'x')"))
                .Should().Contain("ClrCursorFilter");

            Plan(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE COALESCE(JSON_VALUE(c.\"DOC\", '$.name'), 'none') <> 'x'"))
                .Should().Contain("ClrCursorFilter");
        }

        /// <summary>
        /// <c>IS NULL</c> over a predicate stays in process, and so does the <c>COALESCE</c> that
        /// expands to one.
        /// </summary>
        /// <remarks>
        /// <c>COALESCE(p, FALSE)</c> is <c>CASE WHEN p IS NOT NULL THEN p ELSE FALSE END</c>, and the
        /// service has no way to ask where <c>p</c> is unknown: its comparisons are two-valued over a
        /// null where SQL's are not. Measured against the emulator,
        /// <c>NOT COALESCE(category &lt;&gt; 'bikes', FALSE)</c> lost the document whose category is
        /// null. Nothing restricts the read in its place, the predicate observing absence.
        /// </remarks>
        [Fact]
        public void IsNullOverAPredicateStaysInProcess()
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE NOT COALESCE(c.\"$.category\" <> 'bikes', FALSE)");

            Plan(best).Should().Contain("ClrCursorFilter", "the predicate is Calcite's to answer: " + Plan(best));
            Render(FindCosmos(best)).Should().NotContain("WHERE", "and nothing it implies is pushed in its place: " + Render(FindCosmos(best)));
        }

        // ── The comparisons over a text accessor ──────────────────────────────────────
        //
        // JSON_VALUE read as text renders the value at the path and Calcite compares that rendering;
        // the service compares the raw value. They agree on a stored string, whose rendering is
        // itself, and nowhere else -- the orders differ in kind, a boolean sorting before a number
        // and a number before any string at the service, while as text `true` sorts after `bikes`
        // and `30` before it. Measured over the typed container, one document per JSON type.

        /// <summary>
        /// An ordering comparison pushes where the value is a string, and admits the rest.
        /// </summary>
        [Fact]
        public void AnOrderingComparisonOverATextAccessorIsWeakenedToTheStringCase()
        {
            var sql = Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') > 'steel'")));

            sql.Should().Contain("NOT IS_STRING(c.name)");
            sql.Should().Contain("c.name > @p0");

            // The escape hatch admits only what can render past the literal (h07, listed, tighter): `true`
            // sorts after 'steel' and no number's rendering does, and the accessor answers null where the
            // path is absent or null, which no comparison keeps.
            sql.Should().Contain("IS_BOOL(c.name)");
            sql.Should().NotContain("IS_DEFINED(c.name)");
        }

        /// <summary>
        /// And the comparison itself stays above, because the pushed form is a superset.
        /// </summary>
        [Fact]
        public void TheOrderingComparisonStaysAboveTheWeakening()
        {
            var plan = Plan(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') > 'steel'"));

            plan.Should().Contain("ClrCursorFilter", "the comparison is Calcite's to make: " + plan);
        }

        /// <summary>
        /// An array's element is a path S reads as any other, and its ordering is weakened as any path's is, its weakening's
        /// type tests read over the element's raw value as of a path holding it.
        /// </summary>
        /// <remarks>
        /// <c>$.tags[0]</c> has no document path, and was read as a value its type alone knew: a string, which R1
        /// then proved against a literal below U+D800. So the comparison was sent exact, <c>WHERE c.tags[0] &lt; @p0</c>,
        /// with no type test and nothing rechecked, and a stored number or boolean, which Calcite compares as its text
        /// (<c>'5' &lt; 'm'</c>, <c>'true' &gt; 'BIKES'</c>) and the service across types, was lost — measured on the
        /// emulator and on Azure. The IR read an element as one opaque term until the switch (h15), which reads its path
        /// as the loader has since h07 (<c>CosmosDocumentPaths</c>), so S weakens the comparison as any path's: the
        /// string's comparison beside its type test, and past the literal a boolean, which renders there, rechecked above.
        /// The filter beneath read the test over an element as opaque, the translator's, until h15b, and from h15b as the
        /// element reading, which no row measured, so it declined the weakening and nothing was pushed. Since
        /// <c>Calcite.ReadingsOfAnIndexAreAsOfAPath</c> measured the accessor re-typed <c>ANY</c> of an element, and each
        /// test's body over it, as of a path holding it, the filter beneath reads the weakening's tests as a path's, and
        /// S writes them as it writes a path's: h15's documents, spelled as S spells them. At <c>&gt;=</c> it drops the
        /// presence h15 sent beside them, which the boolean's arm implies. RU, never rows.
        /// </remarks>
        [Theory]
        [InlineData("$.tags[0]", "<", "WHERE (IS_DEFINED(c.tags[0]) AND ((c.tags[0] < @p0) OR NOT IS_STRING(c.tags[0])))")]
        [InlineData("$.tags[0]", ">=", "WHERE ((IS_BOOL(c.tags[0]) OR (c.tags[0] >= @p0)) AND ((c.tags[0] >= @p1) OR NOT IS_STRING(c.tags[0])))")]
        [InlineData("$.a[0]", "<", "WHERE (IS_DEFINED(c.a[0]) AND ((c.a[0] < @p0) OR NOT IS_STRING(c.a[0])))")]
        [InlineData("$.a.b[0]", "<", "WHERE (IS_DEFINED(c.a.b[0]) AND ((c.a.b[0] < @p0) OR NOT IS_STRING(c.a.b[0])))")]
        public void AnElementsOrderingIsWeakenedAsAPathsIs(string path, string op, string where)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '{path}') {op} 'm'");

            Render(FindCosmos(best)).Should().EndWith(where);
            Plan(best).Should().Contain("ClrCursorFilter", "and the comparison is Calcite's to make: " + Plan(best));
        }

        /// <summary>
        /// <c>RETURNING VARIANT</c> holds what it reads in no box, so its equality with a string is FALSE and its
        /// inequality TRUE wherever the path holds the string, and its null test TRUE where the path holds an object:
        /// every filter over it is Calcite's, a comparison, a null test and a type test, of a path and of an element
        /// alike, and so is one over an item of it or an accessor over it, which Calcite reads through its value.
        /// </summary>
        /// <remarks>
        /// The loader read the accessor typed <c>VARIANT</c> as the raw value, as it reads the one re-typed <c>ANY</c>,
        /// so the equality was sent exactly, <c>WHERE (c.category = @p0)</c>, keeping the bikes Calcite drops, and the
        /// inequality dropped the documents Calcite keeps; the null test was sent as the raw value's, <c>NOT
        /// IS_DEFINED(c.category) OR IS_NULL(c.category)</c>, dropping a document holding an object there, which
        /// Calcite keeps; once an element's raw value was read as a path's, an element's was sent so too. It is a
        /// <c>RETURNING</c> of its own type, whose value no row measured (<c>Calcite.VariantEqualsOnlyItsOwnBox</c>).
        /// An item of it was resolved to the path beneath and its null test sent as the raw value's there, <c>(NOT
        /// IS_DEFINED(c.category.a) OR IS_NULL(c.category.a))</c>, dropping a document holding <c>{"a":1}</c> at the
        /// path, whose item Calcite reads as null because the accessor is; it addresses no path now, nor does what reads
        /// through it (<c>CosmosRexShapes.IsJsonAccessor</c>).
        /// </remarks>
        [Theory]
        [InlineData("$.category", "{0} = 'bikes'")]
        [InlineData("$.category", "{0} <> 'bikes'")]
        [InlineData("$.category", "{0} IS NULL")]
        [InlineData("$.category", "{0} IS NOT NULL")]
        [InlineData("$.category", "IS_STRING({0})")]
        [InlineData("$.tags[0]", "{0} = 'bikes'")]
        [InlineData("$.tags[0]", "{0} <> 'bikes'")]
        [InlineData("$.tags[0]", "{0} IS NULL")]
        [InlineData("$.tags[0]", "{0} IS NOT NULL")]
        [InlineData("$.tags[0]", "IS_STRING({0})")]
        [InlineData("$.category", "{0}['a'] IS NULL")]
        [InlineData("$.category", "{0}['a'] IS NOT NULL")]
        [InlineData("$.category", "{0}['a']['b'] IS NULL")]
        [InlineData("$.category", "{0}[1] IS NULL")]
        [InlineData("$.category", "JSON_VALUE({0}, '$.a') IS NULL")]
        public void AFilterOverAReturningVariantIsCalcites(string path, string filter)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE " + string.Format(filter, $"JSON_VALUE(c.\"DOC\", '{path}' RETURNING VARIANT)"));

            Render(FindCosmos(best)).Should().Be("SELECT VALUE c FROM products c", "no reading of the path is sent: " + Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter", "the filter is Calcite's to evaluate: " + Plan(best));
        }

        /// <summary>
        /// <c>RETURNING ANY</c> is the scalar at the path, and null over an array or an object, where the service holds the
        /// array or the object as it stands; and an ordering of it raises across types. So whatever reads it is Calcite's: a
        /// filter comparing it, testing it for null, casting it to text or subscripting it, and a column selecting it or a
        /// cast of it.
        /// </summary>
        /// <remarks>
        /// It is Calcite's operator typed <c>ANY</c>, which the adapter's raw accessor was, the two one call, so it was read
        /// as the raw value: a selected cast of it to text was sent as <c>c.category</c> and rendered an array or an object
        /// where Calcite answers null, its null test was sent as the raw value's, dropping a document holding an array, and
        /// its ordering was sent where Calcite raises. The raw accessor is an operator of its own now
        /// (<c>CosmosOperators.RawAccessor</c>), and <c>RETURNING ANY</c> addresses no path
        /// (<c>CosmosRexShapes.IsAnyReturningJsonValue</c>).
        /// </remarks>
        [Theory]
        [InlineData("{0} = 'bikes'")]
        [InlineData("{0} <> 'bikes'")]
        [InlineData("{0} IS NULL")]
        [InlineData("{0} IS NOT NULL")]
        [InlineData("{0} > 'a'")]
        [InlineData("CAST({0} AS VARCHAR) = 'bikes'")]
        [InlineData("CAST({0} AS VARCHAR) <> 'bikes'")]
        [InlineData("{0}[1] IS NULL")]
        [InlineData("{0}['a'] = 'x'")]
        public void AFilterOverAReturningAnyIsCalcites(string filter)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE " + string.Format(filter, "JSON_VALUE(c.\"DOC\", '$.category' RETURNING ANY)"));

            Render(FindCosmos(best)).Should().Be("SELECT VALUE c FROM products c", "no reading of the path is sent: " + Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter", "the filter is Calcite's to evaluate: " + Plan(best));
        }

        /// <summary>
        /// A column selecting a <c>RETURNING ANY</c>, a cast of it to text, a <c>COALESCE</c> of that or a subscript of it is
        /// computed in process, over the document: none reads the path as the service holds it.
        /// </summary>
        [Theory]
        [InlineData("{0}")]
        [InlineData("CAST({0} AS VARCHAR)")]
        [InlineData("COALESCE(CAST({0} AS VARCHAR), 'none')")]
        [InlineData("{0}[1]")]
        public void AColumnOverAReturningAnyIsCalcites(string column)
        {
            var best = PlanToAsync($"SELECT {string.Format(column, "JSON_VALUE(c.\"DOC\", '$.category' RETURNING ANY)")} AS \"v\" FROM products AS c");

            Render(FindCosmos(best)).Should().NotContain("c.category", "no reading of the path is sent: " + Plan(best));
            Plan(best).Should().MatchRegex("ClrCursor(Project|Calc)", "the column is Calcite's to compute: " + Plan(best));
        }

        /// <summary>
        /// A <c>JSON_QUERY</c> typed <c>ANY</c> or <c>VARIANT</c> is null over every scalar and the structure over an array or an
        /// object, so of the value at the path no more is sent for it than its null test reads, the path's kind: a cast of it to
        /// text compared or listed, at the id and the partition key too, the <c>VARIANT</c> one's tested, and a comparison of
        /// it with a number. A cast of it to a boolean is <c>CosmosBooleanPlanningTests</c>'.
        /// </summary>
        /// <remarks>
        /// Its type is the stored value's, and the readers that took the type for the value sent the path: <c>CAST(… AS
        /// VARCHAR) = 'bikes'</c> as <c>c.category = @p0</c> and <c>= 'p1'</c> over the id as <c>c.id = @p0</c>, and
        /// <c>&gt; 2</c> as <c>c.category &gt; @p0</c>, each keeping a stored scalar Calcite reads as null
        /// (<c>CosmosRexShapes.IsStoredDocumentValue</c>). A cast of the <c>VARIANT</c> one to text raises over the structure
        /// it holds in no box, and its null test, read through the cast as the path's kind, kept the objects and the arrays
        /// Calcite raises over (<c>CosmosRexShapes.StripTextCast</c>).
        /// </remarks>
        [Theory]
        [InlineData("ANY", "$.category", "CAST({0} AS VARCHAR) = 'bikes'")]
        [InlineData("ANY", "$.category", "CAST({0} AS VARCHAR) IN ('bikes', 'tools')")]
        [InlineData("ANY", "$.id", "CAST({0} AS VARCHAR) = 'p1'")]
        [InlineData("ANY", "$.category", "{0} > 2")]
        [InlineData("ANY", "$.category", "{0} <= 2")]
        [InlineData("VARIANT", "$.category", "CAST({0} AS VARCHAR) = 'bikes'")]
        [InlineData("VARIANT", "$.category", "CAST({0} AS VARCHAR) IN ('bikes', 'tools')")]
        [InlineData("VARIANT", "$.id", "CAST({0} AS VARCHAR) = 'p1'")]
        [InlineData("VARIANT", "$.category", "CAST({0} AS VARCHAR) IS NOT NULL")]
        [InlineData("VARIANT", "$.category", "CAST({0} AS VARCHAR) IS NULL")]
        public void AFilterOverAJsonQueryTypedAsADocumentValueIsCalcites(string returning, string path, string filter)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE " + string.Format(filter, $"JSON_QUERY(c.\"DOC\", '{path}' RETURNING {returning})"));
            var sent = Render(FindCosmos(best));
            var where = sent.Contains(" WHERE ", StringComparison.Ordinal) ? sent[(sent.IndexOf(" WHERE ", StringComparison.Ordinal) + 7)..] : "";

            System.Text.RegularExpressions.Regex.Replace(where, @"IS_(ARRAY|OBJECT|DEFINED|NULL)\(c\.\w+\)", "").Should().NotMatchRegex(@"c\.(category|id)\b", "no more of the path is sent than its kind: " + Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter", "the filter is Calcite's to evaluate: " + Plan(best));
        }

        /// <summary>
        /// A cast to text of an item of a <c>JSON_QUERY</c> typed <c>VARIANT</c> is computed in process wherever it is compared,
        /// listed, negated or matched, at the id and the partition key too: Calcite holds the member in no box, and its cast
        /// raises over every member there is.
        /// </summary>
        /// <remarks>
        /// The item's type is the stored value's, and the readers that took it for the stored member sent it as the path:
        /// <c>= 'bikes'</c> as <c>c.category = @p0</c>, <c>= 'p1'</c> as <c>c.id = @p0</c>, <c>LIKE 'b%'</c> as a
        /// <c>STARTSWITH</c>, each answering where Calcite raises (<c>CosmosRexShapes.IsStoredDocumentValue</c>). Its null
        /// test, which sends the presence alone, stays as their pair.
        /// </remarks>
        [Theory]
        [InlineData("CAST({0}['category'] AS VARCHAR) = 'bikes'")]
        [InlineData("CAST({0}['id'] AS VARCHAR) = 'p1'")]
        [InlineData("CAST({0}['category'] AS VARCHAR) IN ('bikes', 'tools')")]
        [InlineData("NOT (CAST({0}['category'] AS VARCHAR) <> 'bikes')")]
        [InlineData("CAST({0}['category'] AS VARCHAR) LIKE 'b%'")]
        [InlineData("CAST({0}['category'] AS VARCHAR) IS NOT NULL")]
        public void AnItemOfAJsonQueryTypedVariantIsCalcites(string filter)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE " + string.Format(filter, "JSON_QUERY(c.\"DOC\", '$' RETURNING VARIANT)"));
            var sent = Render(FindCosmos(best));
            var where = sent.Contains(" WHERE ", StringComparison.Ordinal) ? sent[(sent.IndexOf(" WHERE ", StringComparison.Ordinal) + 7)..] : "";

            System.Text.RegularExpressions.Regex.Replace(where, @"IS_(ARRAY|OBJECT|DEFINED|NULL)\(c\.[\w.]+\)", "").Should().NotMatchRegex(@"c\.(category|id)\b", "no more of the path is sent than its presence: " + Plan(best));
            sent.Should().NotContain("STARTSWITH", "nor a match of it: " + Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter", "the filter is Calcite's to evaluate: " + Plan(best));
        }

        /// <summary>
        /// A <c>JSON_QUERY</c> returning a scalar type is computed in process, and so is whatever reads it, its null test and a
        /// cast of it among them: Calcite casts the structure the path holds to the type, raising over every one, and is null
        /// over a scalar.
        /// </summary>
        /// <remarks>
        /// Read as the path, its null test was sent as the path's kind, <c>(IS_ARRAY(c.category) OR
        /// IS_OBJECT(c.category))</c>, and its inequality as the path's beside the kind, each keeping the documents Calcite
        /// raises over (<c>CosmosRexShapes.IsConvertingJsonQuery</c>).
        /// </remarks>
        [Theory]
        [InlineData("INTEGER", "{0} IS NOT NULL")]
        [InlineData("INTEGER", "{0} IS NULL")]
        [InlineData("INTEGER", "{0} <> 5")]
        [InlineData("INTEGER", "CAST({0} AS VARCHAR) IS NOT NULL")]
        [InlineData("DOUBLE", "{0} <> 2.5")]
        [InlineData("DOUBLE", "{0} IS NULL")]
        [InlineData("BOOLEAN", "{0} IS NOT NULL")]
        [InlineData("DATE", "{0} IS NOT NULL")]
        public void AJsonQueryReturningAScalarTypeIsCalcites(string returning, string filter)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE " + string.Format(filter, $"JSON_QUERY(c.\"DOC\", '$.category' RETURNING {returning})"));

            Render(FindCosmos(best)).Should().NotContain("c.category", "no reading of the path is sent: " + Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter", "the filter is Calcite's to evaluate: " + Plan(best));
        }

        /// <summary>
        /// A column casting a <c>JSON_QUERY</c> typed <c>ANY</c> to text, or reading that cast, is computed in process: the
        /// text of a scalar is no text Calcite's column holds.
        /// </summary>
        /// <remarks>
        /// It was rendered as the path read as text (<c>CosmosRexTranslator.TryRenderedTextOperand</c>), which carries a stored
        /// string, number or boolean where Calcite's column is null.
        /// </remarks>
        [Theory]
        [InlineData("CAST({0} AS VARCHAR)")]
        [InlineData("COALESCE(CAST({0} AS VARCHAR), 'none')")]
        [InlineData("UPPER(CAST({0} AS VARCHAR))")]
        [InlineData("CAST({0} AS VARCHAR) || 'x'")]
        public void AColumnOverAJsonQueryTypedAnyIsCalcites(string column)
        {
            var best = PlanToAsync($"SELECT {string.Format(column, "JSON_QUERY(c.\"DOC\", '$.category' RETURNING ANY)")} AS \"v\" FROM products AS c");

            Render(FindCosmos(best)).Should().NotContain("c.category", "no reading of the path is sent: " + Plan(best));
            Plan(best).Should().MatchRegex("ClrCursor(Project|Calc)", "the column is Calcite's to compute: " + Plan(best));
        }

        /// <summary>
        /// A <c>RETURNING VARIANT</c>, or an item of one, is no raw value, whether a view's column holds it or a filter over the
        /// view reads it from the view's document, so nothing derived through it drops a document Calcite keeps: each form the
        /// split rule pushes of a filter over the view, read beneath the view as the filter rule reads it there, is judged on
        /// both targets over every document Calcite keeps of the whole condition, the path absent, a JSON null, a number, an
        /// empty and a full array, and an empty, a full and a nested object, each with and without the name.
        /// </summary>
        /// <remarks>
        /// Bound to its path, the column read through its field as the raw value, and S, asked to weaken the filter over the
        /// view, proved <c>IS_NULL(c.x) OR IS_DEFINED(c.name) OR NOT IS_DEFINED(c.x)</c> of the disjunction and <c>IS_NULL(c.x)
        /// OR NOT IS_DEFINED(c.x)</c> beside <c>IS_DEFINED(c.name)</c> of the <c>CASE</c>, each false over <c>{"x":[]}</c>, which
        /// Calcite keeps: Calcite holds what <c>RETURNING VARIANT</c> reads in no box, and it is null over an array or an
        /// object. An item of it, resolved to <c>c.x.a</c>, proved the same of <c>c.x.a</c>, false over <c>{"x":{"a":1}}</c>,
        /// where Calcite's item is null because the accessor is, whether a view's column held it or the filter read it from the
        /// document the view passes up or renames. It addresses no path, nor does what reads through it
        /// (<c>CosmosRexShapes.IsJsonAccessor</c>, the gate the resolver and a projection's binding ask), so no weakening is
        /// derived through either.
        /// </remarks>
        [Theory]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)", "t.\"v\"")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)['a']", "t.\"v\"")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.x' RETURNING VARIANT)['a']['b']", "t.\"v\"")]
        [InlineData("c.\"DOC\"", "JSON_VALUE(t.\"DOC\", '$.x' RETURNING VARIANT)['a']")]
        [InlineData("c.\"DOC\"", "JSON_VALUE(t.\"DOC\", '$.x' RETURNING VARIANT)['a']['b']")]
        [InlineData("c.\"DOC\"", "JSON_VALUE(t.\"v\", '$.x' RETURNING VARIANT)['a']")]
        public void AWeakeningOverAViewThroughAReturningVariantKeepsWhatCalciteKeeps(string column, string tested)
        {
            var view = $"SELECT t.\"DOC\" FROM (SELECT c.\"DOC\", {column} AS \"v\" FROM products AS c) AS t WHERE ";
            var values = new J?[]
            {
                null, new J.Null(), new J.Num(1m), new J.Arr([]), new J.Arr([new J.Num(1m)]),
                new J.Obj(new SortedDictionary<string, J>()), new J.Obj(new SortedDictionary<string, J> { ["a"] = new J.Num(1m) }),
                new J.Obj(new SortedDictionary<string, J> { ["a"] = new J.Obj(new SortedDictionary<string, J> { ["b"] = new J.Num(1m) }) }),
            };
            var documents = values.SelectMany(value => new[] { false, true }.Select(named =>
            {
                var properties = new SortedDictionary<string, J> { ["id"] = new J.Str("x1") };
                if (value is not null)
                    properties["x"] = value;
                if (named)
                    properties["name"] = new J.Str("steel");
                return new J.Obj(properties);
            })).ToList();

            foreach (var condition in new[]
            {
                $"{tested} IS NULL OR INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'",
                $"CASE WHEN {tested} IS NULL THEN INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' ELSE FALSE END",
            })
            {
                var filter = Filters(PlanLogical(view + condition)).Single();
                var project = filter.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
                CosmosImplementor.TryBindOutput(project.getInput(), out var fields, out var readings, out _).Should().BeTrue();

                // Calcite in process: the whole condition over the scan's binding.
                var calcite = CalciteInProcess.Compile(RelOptUtil.pushPastProject(filter.getCondition(), project), fields, readings);
                calcite.Should().NotBeNull(condition);

                // The half as the rule splits it, read beneath the view as the filter rule reads it there.
                var rex = filter.getCluster().getRexBuilder();
                var (pushable, _) = Adapter.Rel.Convert.CosmosFilterSplitRule.Split(filter, _table.Container, admit: true);
                var forms = new List<ServiceForm>();
                if (pushable.Count > 0)
                {
                    var beneath = RelOptUtil.pushPastProject(RexUtil.composeConjunction(rex, Java(pushable)), project);
                    var planned = CosmosFactRewriter.Planned(beneath, fields, _table.Container, CosmosImplementor.DefaultRootAlias, rex, readings);
                    var statement = CosmosFilterStatement.Of(planned, fields, readings, _table.Container, rex);
                    forms.AddRange(Enumerable.Range(0, statement.Conjuncts.Count).Select(statement.Form).OfType<ServiceForm>());
                }

                var kept = documents.Where(document => calcite!(document) == Truths.True).ToList();
                kept.Should().NotBeEmpty(condition);
                kept.SelectMany(document => forms.SelectMany(form => new[] { RenderingTarget.Azure, RenderingTarget.Emulator }
                        .Where(target => CosmosEval.On(form, document, target) is { } outcome && outcome != ServiceOutcomes.True)
                        .Select(target => $"Calcite keeps {Documents.Json(document)}; {target} drops it under {form}")))
                    .Should().BeEmpty($"{condition} over {column} pushes [{string.Join(" & ", pushable)}]");
            }

            static java.util.List Java(IEnumerable<RexNode> nodes)
            {
                var list = new java.util.ArrayList();
                foreach (var node in nodes)
                    list.add(node);
                return list;
            }
        }

        /// <summary>
        /// Two typed accessors over elements are two paths no fact is about, either of which may hold a JSON null.
        /// </summary>
        /// <remarks>
        /// Read by their type alone, neither had a null class, and the comparison was sent as it stands: the service
        /// compares a JSON null with a JSON null as equal values, and <c>&lt;=</c> and <c>=</c> keep the row Calcite's
        /// unknown drops (R3).
        /// </remarks>
        [Theory]
        [InlineData("<=")]
        [InlineData("=")]
        public void TwoElementsWhichMayBothBeNullAreNotComparedAtTheService(string op)
        {
            var best = PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.a[0]' RETURNING INTEGER) {op} JSON_VALUE(c.\"DOC\", '$.b[0]' RETURNING INTEGER)");
            var sql = Render(FindCosmos(best));

            sql.Should().NotContain($"(c.a[0] {op} c.b[0])", "a null on both sides is equal at the service: " + sql);
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's to make: " + Plan(best));
        }

        /// <summary>
        /// A <c>CASE</c> that may write a JSON null is not compared at the service with a path that may hold one.
        /// </summary>
        /// <remarks>
        /// A value the service computes was read with no null class, and the comparison was sent as it stands:
        /// <c>((c.category = @p0) ? @p1 : c.price) &lt;= c.price</c>, with <c>@p1</c> a null, keeps every bike whose
        /// price is a JSON null at the service, where Calcite's comparison with a null is unknown. Where Calcite reads
        /// null, a computed value may hold any other JSON type.
        /// </remarks>
        [Fact]
        public void ACaseThatMayWriteANullIsNotComparedWithANullablePath()
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE CASE WHEN c.\"$.category\" = 'bikes' THEN CAST(NULL AS INTEGER) ELSE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) END <= JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER)");
            var sql = Render(FindCosmos(best));

            sql.Should().NotContain("<= c.price", "a null on both sides is equal at the service: " + sql);
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's to make: " + Plan(best));
        }

        /// <summary>
        /// The inequality is sent exactly, guarded by the accessor's null set.
        /// </summary>
        /// <remarks>
        /// An equality against text no non-string renders as is exact; its negation is too, once the cells the
        /// accessor answers null for are kept out: an absent path, a JSON null, an object and an array, where the raw
        /// value compares unequal to anything. Measured, <c>label &lt;&gt; 'bikes'</c> unguarded gained the array and
        /// the object. The translator weakened it to the string case; S proves the guarded form exact.
        /// </remarks>
        [Fact]
        public void AnInequalityOverATextAccessorIsSentExactly()
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') <> 'steel'");

            Render(FindCosmos(best)).Should().EndWith("WHERE (IS_DEFINED(c.name) AND NOT IS_NULL(c.name) AND IS_PRIMITIVE(c.name) AND (c.name != @p0))");
            Plan(best).Should().NotContain("ClrCursorFilter", "an exact form has nothing to recheck: " + Plan(best));
        }

        /// <summary>
        /// The equality under a <c>NOT</c> pushes, guarded by the accessor's null set.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The inequality's problem without the inequality: under a negation the comparison has to be
        /// true wherever SQL's is unknown, so that the <c>NOT</c> above discards the row, and over the
        /// accessor that is wherever it is null — at an object and an array as well as an absent path
        /// and a JSON null. The guard named the last two only. Measured over the typed container,
        /// <c>NOT (label = 'bikes')</c> kept the array and the object, and so did the same equality
        /// under a negated conjunction and a negated disjunction.
        /// </para>
        /// <para>
        /// A typed <c>RETURNING</c> the same, with the type it names: its <c>!=</c> was restricted
        /// to the type in the positive position and its <c>=</c> was not under a <c>NOT</c>, so an
        /// object at the path was kept there. The raw value is null only where the path is absent or
        /// holds null, and keeps the guard it had.
        /// </para>
        /// </remarks>
        [Fact]
        public void ANegatedEqualityOverAnAccessorIsGuardedByItsNullSet()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE NOT (JSON_VALUE(c.\"DOC\", '$.label') = 'bikes')"))
                .Should().EndWith("WHERE (NOT ((c.label = @p0) OR IS_NULL(c.label) OR NOT IS_DEFINED(c.label) OR NOT IS_PRIMITIVE(c.label)))");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE NOT (JSON_VALUE(c.\"DOC\", '$.metadata' RETURNING INTEGER) = 5)"))
                .Should().EndWith("WHERE (NOT ((c.metadata = @p0) OR IS_NULL(c.metadata) OR NOT IS_DEFINED(c.metadata) OR NOT IS_NUMBER(c.metadata)))");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE NOT (c.\"$.category\" = 'bikes')"))
                .Should().EndWith("WHERE (NOT ((c.category = @p0) OR IS_NULL(c.category) OR NOT IS_DEFINED(c.category)))");
        }

        /// <summary>
        /// <c>LIKE</c> over the accessor sends <c>STARTSWITH</c>, exact where no value of another kind renders as its prefix.
        /// </summary>
        /// <remarks>
        /// Measured: <c>label LIKE '3%'</c> matches the stored number 30, which renders as
        /// <c>30</c>, and the service's <c>STARTSWITH</c> over a number is undefined rather than
        /// true. The translator pushed the string case with <c>STARTSWITH</c>, and S sent the presence until the switch
        /// (h15), which reads <c>LIKE</c> of any place with an affix's template per test (<c>likeunits</c>,
        /// <c>likereads</c>): no number or boolean renders as <c>st</c> leads, so <c>LIKE 'st%'</c> is the string's
        /// <c>STARTSWITH</c>, and the statement is sent whole.
        /// </remarks>
        [Fact]
        public void LikeOverATextAccessorSendsStartsWith()
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') LIKE 'st%'");

            Render(FindCosmos(best)).Should().Be("SELECT VALUE { \"id\": c.id } FROM products c WHERE STARTSWITH(c.name, @p0)");
            Plan(best).Should().NotContain("ClrCursorFilter", "the pattern is the service's to match: " + Plan(best));
        }

        // ── The same comparisons over a view's column ─────────────────────────────────
        //
        // A view projects the accessor under an alias, and a caller's predicate arrives over the
        // alias: a field reference the binding resolves to the path, which is right, and which said
        // nothing about the column being the rendering rather than the value. The comparison pushed
        // raw -- the very one the accessor's own spelling is declined for -- and where a host
        // transposed the filter below the projection, the accessor was inlined and implementation
        // refused the statement (#83). The binding now carries how each column is read.

        /// <summary>
        /// A view over the container, in the shape every typed caller writes: an accessor under an
        /// alias, restricted to one kind of document.
        /// </summary>
        const string View = "(SELECT JSON_VALUE(x.\"DOC\", '$.name' RETURNING VARCHAR) AS \"Name\" FROM products AS x WHERE JSON_VALUE(x.\"DOC\", '$.category' RETURNING VARCHAR) = 'bikes') AS p";

        /// <summary>
        /// <c>LIKE</c> over the view's column sends what the accessor's spelling sends, <c>STARTSWITH</c>, exact.
        /// </summary>
        [Fact]
        public void LikeOverAViewsTextColumnSendsStartsWith()
        {
            var best = PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE p.\"Name\" LIKE 'st%'");

            Render(FindCosmos(best)).Should().EndWith("WHERE ((c.category = @p0) AND STARTSWITH(c.name, @p1))");
            Plan(best).Should().NotContain("ClrCursorFilter", "the pattern is the service's to match: " + Plan(best));
        }

        /// <summary>
        /// And under a host's rewrites, which is where it failed rather than merely erred: the filter
        /// transposed below the projection, the accessor inlined, the statement refused.
        /// </summary>
        /// <remarks>
        /// A weakening named the raw value with a cast to <c>ANY</c> rather than by re-typing the field, which is what
        /// made it survive: the transpose replaces the field with the projection's expression and a re-typed field would
        /// lose the type that said it (<c>RenderingRexBuilder.RawValue</c>). Since the switch (h15) the <c>LIKE</c> is
        /// sent whole, exact, the transposed filter reading the inlined accessor as the same path.
        /// </remarks>
        [Fact]
        public void LikeOverAViewsTextColumnSurvivesAHostsTransposition()
        {
            var best = PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE p.\"Name\" LIKE 'st%'", hostRewrites: true);
            var plan = Plan(best);

            Render(FindCosmos(best)).Should().EndWith("WHERE ((c.category = @p0) AND STARTSWITH(c.name, @p1))");
            plan.Should().NotContain("ClrCursorFilter", "the pattern is the service's to match: " + plan);
        }

        /// <summary>
        /// The ordering comparisons the same way.
        /// </summary>
        [Fact]
        public void AnOrderingComparisonOverAViewsTextColumnIsWeakenedToo()
        {
            foreach (var hostRewrites in new[] { false, true })
            {
                var best = PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE p.\"Name\" > 'st'", hostRewrites);
                var sql = Render(FindCosmos(best));

                sql.Should().Contain("NOT IS_STRING(c.name)", "with host rewrites: " + hostRewrites);
                sql.Should().Contain("c.name > @p1", "with host rewrites: " + hostRewrites);

                Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's to make: " + Plan(best));
            }
        }

        /// <summary>
        /// An equality against unambiguous text is exact over the accessor, so it is exact over the
        /// column too, and nothing is left above.
        /// </summary>
        [Fact]
        public void AnExactEqualityOverAViewsTextColumnStillPushesWhole()
        {
            var best = PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE p.\"Name\" = 'steel'");

            Render(FindCosmos(best)).Should().Contain("(c.name = @p1)").And.NotContain("IS_STRING");
            Plan(best).Should().NotContain("ClrCursorFilter", "an exact equality has nothing to recheck: " + Plan(best));
        }

        /// <summary>
        /// And an equality against text a number renders as sends what the accessor's spelling sends: the alternatives, and
        /// the path's presence beside them, which they imply through a reading the facts graph calls coarse (h09, since the
        /// switch, h15).
        /// </summary>
        [Fact]
        public void AnAmbiguousEqualityOverAViewsTextColumnSendsTheAlternatives()
        {
            var best = PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE p.\"Name\" = '30'");

            Render(FindCosmos(best)).Should().EndWith("WHERE ((c.category = @p0) AND (((c.name = @p1) OR (IS_NUMBER(c.name) AND (c.name = @p2))) AND IS_DEFINED(c.name)))");
            Plan(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's to make: " + Plan(best));
        }

        // ── A case fold under LIKE ────────────────────────────────────────────────────
        //
        // `UPPER(x) LIKE '%STEEL%'` is what an ORM writes for a case-insensitive contains, and the
        // service has one natively (#84). Over the accessor it has the rendering gap LIKE has, and is
        // weakened like LIKE: the translator sent the string case as the native function, and S, which
        // reads no pattern, sends the path's presence (O7's listed loss 4). The fold folds as Calcite's
        // does only over ASCII — Calcite writes ß as SS, and the service's case-insensitive match leaves
        // it — so each of these is over a container declaring the path printable ASCII, and the last says
        // what becomes of it where nothing does.

        [Fact]
        public void ACaseFoldedContainsOverAnAccessorSendsThePathsPresence()
        {
            _table = new CosmosTable(AsciiProducts);
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE UPPER(JSON_VALUE(c.\"DOC\", '$.name')) LIKE '%STEEL%'");

            Render(FindCosmos(best)).Should().EndWith("WHERE IS_DEFINED(c.name)");
            Plan(best).Should().Contain("ClrCursorFilter", "the fold and the pattern are Calcite's to apply: " + Plan(best));
        }

        [Fact]
        public void ACaseFoldedPrefixOverAViewsColumnSendsThePathsPresence()
        {
            _table = new CosmosTable(AsciiProducts);

            foreach (var hostRewrites in new[] { false, true })
                Render(FindCosmos(PlanToAsync($"SELECT p.\"Name\" FROM {View} WHERE LOWER(p.\"Name\") LIKE 'st%'", hostRewrites)))
                    .Should().EndWith("WHERE ((c.category = @p0) AND IS_DEFINED(c.name))", "with host rewrites: " + hostRewrites);
        }

        /// <summary>
        /// Over a path the row model types <c>ANY</c> the fold reads the value the service holds there
        /// cast to text, whose characters are the path's only where it holds a scalar: an object cast
        /// to text is the JSON of what it holds, which no pattern bounds. No row measured a string
        /// function over a <c>VARIANT</c> column cast to text, so S has no image of the call, and the
        /// fold and the pattern run in process however the path is declared, a string of ASCII among
        /// them: no <c>ENDSWITH</c> goes down. A witness read through the cast gives it rows (TODO.md,
        /// the string functions over a raw reading).
        /// </summary>
        [Fact]
        public void ACaseFoldedSuffixOverARawPathIsFoldedInProcess()
        {
            foreach (var products in new[] { AsciiStringProducts, AsciiProducts })
            {
                _table = new CosmosTable(products);
                var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE UPPER(c.\"$.category\") LIKE '%KES'");
                Render(FindCosmos(best)).Should().NotContain("ENDSWITH").And.NotContain("UPPER(");
                Plan(best).Should().Contain("ClrCursorFilter", "the fold and the pattern are Calcite's to apply: " + Plan(best));
            }
        }

        /// <summary>
        /// Where nothing proves the path ASCII the fold and the pattern stay in process, under the guard and without it:
        /// measured, <c>UPPER(s) LIKE '%SS%'</c> rewritten as <c>CONTAINS(s, 'SS', true)</c> lost <c>aßb</c> on both
        /// targets, and the weakening could not bring it back. What goes down is the presence the comparison implies.
        /// </summary>
        [Fact]
        public void ACaseFoldOverAPathNotProvedAsciiStaysInProcess()
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE UPPER(JSON_VALUE(c.\"DOC\", '$.name')) LIKE '%STEEL%'");
            var sql = Render(FindCosmos(best));

            sql.Should().NotContain("CONTAINS(").And.NotContain("UPPER(");
            sql.Should().Contain("IS_DEFINED(c.name)");
            Plan(best).Should().Contain("ClrCursorFilter", "the fold and the pattern are Calcite's to apply: " + Plan(best));

            var raw = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE UPPER(c.\"$.category\") LIKE '%KES'");
            Render(FindCosmos(raw)).Should().NotContain("ENDSWITH(").And.NotContain("UPPER(");
        }

        // ── A comparison through RETURNING ────────────────────────────────────────────
        //
        // RETURNING is a typed extraction rather than a rendering: it participates only where the
        // value is of the type it names. Calcite does not enforce that -- it casts what it extracted
        // and throws when the cast fails, outside the ON ERROR handling that SQL:2016 says should
        // answer null (ikvmnet/calcite-dotnet#120). So the adapter restricts, which is closer to the
        // standard than the engine.

        /// <summary>
        /// An inequality through a typed accessor restricts to the type it names.
        /// </summary>
        /// <remarks>
        /// It is the only comparison that has to. Measured against a real account: the service's
        /// ordering comparisons are <em>undefined</em> across JSON types, so a stored string is
        /// already absent from <c>c.v &gt; 10</c> and a type test changes nothing. <c>!=</c> is the
        /// exception and answers true for every value of another type — a string, a boolean, an array
        /// and an object all came back — and those are exactly the documents Calcite throws on and
        /// the standard excludes.
        /// </remarks>
        [Fact]
        public void AnInequalityThroughAReturningRestrictsToItsType()
        {
            Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) <> 30")))
                .Should().Contain("IS_NUMBER(c.price)");
        }

        /// <summary>
        /// And the ordering comparisons do not, because the service already restricts them.
        /// </summary>
        [Fact]
        public void AnOrderingThroughAReturningNeedsNoTypeTest()
        {
            foreach (var op in new[] { ">", "<", ">=", "<=" })
            {
                var sql = Render(FindCosmos(PlanToAsync($"SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) {op} 10")));

                sql.Should().NotContain("IS_NUMBER", $"the service's {op} is undefined across types: " + sql);
                sql.Should().Contain($"c.price {op} @p0");
            }
        }

        /// <summary>
        /// An equality needs none either, the service's <c>=</c> not crossing types.
        /// </summary>
        [Fact]
        public void AnEqualityThroughAReturningNeedsNoTypeTest()
        {
            var sql = Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) = 30")));

            sql.Should().NotContain("IS_NUMBER", sql);
            sql.Should().Contain("c.price = @p0");
        }

        /// <summary>
        /// A boolean <c>RETURNING</c> takes the boolean test.
        /// </summary>
        [Fact]
        public void ABooleanReturningTakesTheBooleanTest()
        {
            Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.flag' RETURNING BOOLEAN) <> TRUE")))
                .Should().Contain("IS_BOOL(c.flag)");
        }

        // ── Past a projection that cannot be pushed ──────────────────────────────
        //
        // A view gives a container a relational shape by casting, the row model typing every path
        // ANY. A cast to text is rendered by the reader and pushes; the rest — a width, a numeric
        // target — stays in process, and a sort and row limit above it used to stay with it, reading
        // the container whole to answer a bounded page. Transposed below the projection they push,
        // and the cast runs over the rows that come back.

        /// <summary>
        /// The sort and its row limit reach the statement even though the projection above them
        /// cannot be rendered.
        /// </summary>
        [Fact]
        public void ASortOnAnUncastColumnPushesPastAnUnrenderableProjection()
        {
            var best = PlanToAsync("SELECT c.\"_ts\", CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) AS \"p\" FROM products AS c ORDER BY c.\"_ts\" FETCH NEXT 10 ROWS ONLY");
            var plan = Plan(best);

            plan.Should().Contain("CosmosSort", "the sort belongs at the service: " + plan);
            plan.Should().NotContain("ClrCursorSort", "and must not also remain in process: " + plan);
            plan.Should().Contain("ClrCursorProject", "the cast itself still runs in process: " + plan);

            Render(FindCosmos(best)).Should().Contain("ORDER BY c._ts ASC OFFSET 0 LIMIT 10");
        }

        /// <remarks>
        /// The other half, and the reason this is sound. Ordering by the cast column is not ordering
        /// by the path underneath, so the sort must stay above the projection. Calcite maps the keys
        /// through and declines where any of them is not a plain reference, which is the whole guard.
        ///
        /// Stated <c>NULLS FIRST</c> deliberately: under Calcite's default placement the sort would
        /// be refused on its null placement instead, and the test would pass without saying anything
        /// about the transpose.
        /// </remarks>
        [Fact]
        public void ASortOnTheCastColumnItselfDoesNotTranspose()
        {
            var plan = Plan(PlanToAsync("SELECT c.\"id\", CAST(JSON_VALUE(c.\"DOC\", '$.price') AS INTEGER) AS \"p\" FROM products AS c ORDER BY 2 NULLS FIRST FETCH NEXT 10 ROWS ONLY"));

            plan.Should().NotContain("CosmosSort", "ordering by the cast is not ordering by the path: " + plan);
        }

        /// <summary>
        /// The shape a paged view has, end to end: a predicate, a cast projection, an ordering and a
        /// row limit. All of it belongs at the service.
        /// </summary>
        /// <remarks>
        /// This is the difference the item is about. Answering ten rows used to read every document
        /// the predicate matched; it now reads ten — and, since the cast to text is rendered rather
        /// than declined, nothing is left in process at all.
        /// </remarks>
        [Fact]
        public void APagedViewReadsAPageRatherThanTheMatchingDocuments()
        {
            var best = PlanToAsync(
                "SELECT c.\"id\", CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) AS \"n\" FROM products AS c " +
                "WHERE c.\"$.category\" = 'bikes' ORDER BY c.\"_ts\" FETCH NEXT 10 ROWS ONLY");

            var plan = Plan(best);
            plan.Should().NotContain("ClrCursorProject", "nothing is left for the plan to do: " + plan);

            var sql = Render(FindCosmos(best));

            sql.Should().Contain("WHERE (c.category = @p0)");
            sql.Should().Contain("ORDER BY c._ts ASC OFFSET 0 LIMIT 10");
        }

        /// <remarks>
        /// The control for both: with no cast the projection pushes and the sort goes with it, which
        /// is the plan the transpose is trying to get back to the shape of.
        /// </remarks>
        [Fact]
        public void WithNoCastTheWholeStatementPushesAsBefore()
        {
            var plan = Plan(PlanToAsync("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') AS \"n\" FROM products AS c ORDER BY c.\"_ts\" FETCH NEXT 10 ROWS ONLY"));

            plan.Should().Contain("CosmosSort");
            plan.Should().Contain("CosmosProject");
            plan.Should().NotContain("ClrCursorProject", "nothing is left for the plan to do: " + plan);
        }


        // ── Partial filter pushdown ───────────────────────────────

        /// <summary>
        /// Plans a statement, asking for the CLR convention so that a plan may legitimately
        /// keep some work in Calcite rather than having to be Cosmos throughout.
        /// </summary>
        RelNode PlanToAsync(string sql) => PlanToAsync(sql, hostRewrites: false);

        /// <summary>
        /// Plans a statement to the CLR convention, optionally under the rewrites a host
        /// running Calcite's own rule set brings with it.
        /// </summary>
        /// <remarks>
        /// The three registered are the ones that move a filter past a projection and merge what
        /// lands together — <c>FILTER_PROJECT_TRANSPOSE</c>, <c>PROJECT_FILTER_TRANSPOSE</c> and
        /// <c>FILTER_MERGE</c> — and they are the ones that turned a wrong plan into a failing one:
        /// the transpose copies a Cosmos filter below a Cosmos projection with the projection's
        /// expression inlined, and nothing rechecks what it made. A plan has to survive them because
        /// every connection-based host has them.
        /// <para>
        /// <c>reduce</c> adds a fourth every such host has, <c>FILTER_REDUCE_EXPRESSIONS</c>, which
        /// simplifies every filter the split rule makes: a weakening it cannot read fails the plan. No
        /// executor is set, so it folds no constants; the simplification, which is where a weakening
        /// fails, runs whether or not one is.
        /// </para>
        /// </remarks>
        RelNode PlanToAsync(string sql, bool hostRewrites) => PlanToAsync(sql, hostRewrites, reduce: false);

        RelNode PlanToAsync(string sql, bool hostRewrites, bool reduce) => PlanToAsync(sql, hostRewrites, reduce, null);

        /// <param name="sql">The statement.</param>
        /// <param name="hostRewrites">Whether the three rewrites above are registered.</param>
        /// <param name="reduce">Whether <c>FILTER_REDUCE_EXPRESSIONS</c> is registered.</param>
        /// <param name="listener">A listener added to the planner before the search, or <c>null</c>.</param>
        /// <param name="trimmed">Whether Calcite's field trimmer runs before the search, as a host's prepare runs it.</param>
        RelNode PlanToAsync(string sql, bool hostRewrites, bool reduce, RelOptListener? listener, bool trimmed = false)
        {
            var logical = PlanLogical(sql);
            if (trimmed)
                logical = new org.apache.calcite.sql2rel.RelFieldTrimmer(null, org.apache.calcite.tools.RelBuilder.proto(Contexts.EMPTY_CONTEXT).create(logical.getCluster(), null)).trim(logical);

            var planner = (VolcanoPlanner)logical.getCluster().getPlanner();
            if (listener is not null)
                planner.addListener(listener);

            foreach (var rule in CosmosRules.GetRules(_table.Convention))
                planner.addRule(rule);

            foreach (var rule in Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRules.Rules())
                planner.addRule(rule);

            if (hostRewrites)
            {
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.FILTER_PROJECT_TRANSPOSE);
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.PROJECT_FILTER_TRANSPOSE);
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.FILTER_MERGE);
            }

            if (reduce)
                planner.addRule(org.apache.calcite.rel.rules.CoreRules.FILTER_REDUCE_EXPRESSIONS);

            var desired = logical.getTraitSet().replace(Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorConvention.Instance).simplify();
            planner.setRoot(planner.changeTraits(logical, desired));

            return planner.findBestExp();
        }

        /// <remarks>
        /// INITCAP has no Cosmos form, so the whole predicate used to be declined and every document
        /// crossed the wire. The renderable conjunct is pushed and the rest rechecked above it, which is
        /// sound because dropping a conjunct only ever weakens: the service discards nothing the full
        /// predicate would have kept.
        /// </remarks>
        [Fact]
        public void RenderablePartOfAPredicateIsPushedAndTheRestRechecked()
        {
            var best = PlanToAsync("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND INITCAP(c.\"id\") = 'X'");
            var plan = Plan(best);

            plan.Should().Contain("CosmosFilter");
            plan.Should().Contain("INITCAP");
        }

        /// <summary>
        /// A disjunction whose branch cannot be rendered is pushed as what that branch implies.
        /// </summary>
        /// <remarks>
        /// Dropping a disjunct strengthens, so an <c>OR</c> with an untranslatable branch used to be
        /// declined whole and every document crossed the wire. Since a branch can only be true where
        /// the paths it reads are defined, <c>a OR b</c> pushes <c>a OR IS_DEFINED(…)</c> — implied by
        /// the original, so it discards nothing the original would have kept — and the original is
        /// rechecked above it.
        /// </remarks>
        [Fact]
        public void ADisjunctionWithAnUntranslatableBranchIsWeakened()
        {
            var best = PlanToAsync("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'X'");
            var plan = Plan(best);

            plan.Should().Contain("CosmosFilter", "something should reach the service: " + plan);
            plan.Should().Contain("IS_DEFINED", "the untranslatable branch implies its path is defined: " + plan);
            plan.Should().Contain("INITCAP", "and the original is still rechecked: " + plan);
        }

        /// <summary>
        /// A weakening every document satisfies restricts nothing, and is not pushed.
        /// </summary>
        /// <remarks>
        /// The service states <c>_etag</c> of every document, so the branch's implication — that the path is defined
        /// — makes the weakened disjunction true of every document, and the oracle decides it so: the filter the split
        /// rule pushed is rewritten to nothing. The container is read whole either way, and the original is rechecked.
        /// This weakening used to be pushed, filtering nothing; <c>CosmosDifferentialTests</c> holds the answer to
        /// Calcite's.
        /// </remarks>
        [Fact]
        public void AWeakeningEveryDocumentSatisfiesIsNotPushed()
        {
            var sql = Render(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' OR INITCAP(c.\"_etag\") = 'X'")));

            sql.Should().NotContain("IS_DEFINED", "every document has an _etag: " + sql);
        }

        /// <summary>
        /// A branch that observes a declared field's absence is not pushed: Calcite's test of the field raises.
        /// </summary>
        /// <remarks>
        /// Measured, and the reason the translator's rule was about absence rather than about polarity:
        /// <c>NOT IS_DEFINED(c.x)</c> is true exactly where the path is missing, so a branch containing
        /// it cannot imply the path is there, and weakening it to <c>IS_DEFINED</c> lost rows. S read the
        /// branch whole: its <c>INITCAP</c> needs the path defined and its test needs it absent, so the branch is
        /// never true. Since the raises step F reads a type test of a declared field as Calcite's body does, raising
        /// over every value, and the owner decided on 2026-11-08 that a filter Calcite fails on every row fails as Calcite
        /// fails it: since the switch (h15) nothing of the disjunction is pushed, and the statement fails in process as
        /// Calcite's does.
        /// </remarks>
        [Fact]
        public void ABranchTestingADeclaredFieldIsNotPushed()
        {
            var best = PlanToAsync(
                "SELECT * FROM products AS c " +
                "WHERE c.\"$.category\" = 'bikes' OR (NOT IS_DEFINED(c.\"_etag\") AND INITCAP(c.\"_etag\") = 'X')");

            Render(FindCosmos(best)).Should().Be("SELECT VALUE c FROM products c");
            Plan(best).Should().Contain("ClrCursorFilter", "the disjunction is Calcite's to decide: " + Plan(best));
        }

        /// <summary>
        /// The service's definedness test over a cast of the text to <c>VARCHAR</c> is not pushed, alone, negated, beside a
        /// sibling either way, or over a path declared a required string: it is Calcite's, which cannot implement it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Calcite's body takes apart only a <c>JSON_VALUE</c> or a <c>JSON_QUERY</c>, and fails the statement as it
        /// implements a test over anything else (<c>CosmosTypeTestImplementor</c>), so nothing is sent. The loader read the
        /// cast as the text it renders, as a comparison does, and the test over it as the text's, which the body takes apart,
        /// so S sent <c>WHERE IS_DEFINED(c.v)</c> and answered every document holding <c>v</c>, and over a path declared
        /// required sent no <c>WHERE</c> at all (review 3). The cast is a form of its own as a one-place test's operand
        /// (<c>PredicateAtom.TextCastForm</c>), its row (<c>testreads</c>) the measured raise
        /// (<c>CalciteTypeTestMeasurementTests</c>), and under the owner's decision of 2026-11-08 a filter Calcite fails
        /// on every row fails as Calcite fails it: the test stays Calcite's, and the statement fails as Calcite's does.
        /// </para>
        /// <para>
        /// Beside an <c>AND</c> sibling nothing is sent either: what a split keeps above the half sent is Calcite's, and
        /// the service's test has no body there, so the filter is not split and stays Calcite's whole, which fails the
        /// statement as it is implemented, before a request is made. Negated over a path declared
        /// required, the conjunction keeps no row, but the test raises on every document, so the request is not left out
        /// and the statement fails as Calcite's does
        /// (<c>CosmosDeclaredFactPlanningTests.APresenceTestOverATextCastToVarcharFailsAsCalciteDoes</c>).
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("IS_DEFINED(CAST(JSON_VALUE(c.\"DOC\", '$.v') AS VARCHAR))", false, "SELECT VALUE c FROM products c")]
        [InlineData("NOT IS_DEFINED(CAST(JSON_VALUE(c.\"DOC\", '$.v') AS VARCHAR))", false, "SELECT VALUE c FROM products c")]
        [InlineData("c.\"$.category\" = 'bikes' OR IS_DEFINED(CAST(JSON_VALUE(c.\"DOC\", '$.v') AS VARCHAR))", false, "SELECT VALUE c FROM products c")]
        [InlineData("c.\"$.category\" = 'bikes' AND IS_DEFINED(CAST(JSON_VALUE(c.\"DOC\", '$.v') AS VARCHAR))", false, "SELECT VALUE c FROM products c")]
        [InlineData("IS_DEFINED(CAST(JSON_VALUE(c.\"DOC\", '$.category') AS VARCHAR))", true, "SELECT VALUE c FROM products c")]
        public void ADefinednessTestOverACastOfTheTextIsNotPushed(string condition, bool declared, string sent)
        {
            if (declared)
                _table = new CosmosTable(Products.WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(
                    """{ "type": "object", "required": ["category"], "properties": { "category": { "type": "string" } } }""")!)));

            var best = PlanToAsync("SELECT * FROM products AS c WHERE " + condition);

            Render(FindCosmos(best)).Should().Be(sent, Plan(best));
            Plan(best).Should().Contain("ClrCursorFilter(condition=[", "the test is Calcite's, which cannot implement it: " + Plan(best))
                .And.Contain("IS_DEFINED(CAST(JSON_VALUE($0, ", Plan(best));
        }

        /// <summary>
        /// SQL's own null tests observe absence, and a branch using one is weakened to the null test beside the
        /// presence its other conjunct needs.
        /// </summary>
        /// <remarks>
        /// <c>x IS NULL</c> renders as <c>(NOT IS_DEFINED(x) OR IS_NULL(x))</c>, so it is true where
        /// the path is missing — but its Rex operator belongs to the standard table rather than to the
        /// Cosmos family, so checking only the latter let it through. A branch containing one can be
        /// true with the path absent, and weakening it to <c>IS_DEFINED</c> would have discarded
        /// exactly those rows. S keeps the null test as the branch's own exact form, true where the path is absent. At the
        /// switch (h15) that weakening tested two declared fields, which Calcite's in-process body raises over, so the Rex
        /// builder wrote none of it and nothing was pushed; since h15b it writes each test over the path's accessor re-typed
        /// <c>ANY</c> over the document column, <c>JSON_VALUE($0, '$.category')</c>, which the body takes apart, and the
        /// weakening is pushed again.
        /// </remarks>
        [Fact]
        public void ABranchUsingSqlNullTestsIsWeakenedToItsNullTest()
        {
            var best = PlanToAsync(
                "SELECT * FROM products AS c " +
                "WHERE c.\"id\" = 'x' OR (c.\"$.category\" IS NULL AND INITCAP(c.\"_etag\") = 'X')");

            Render(FindCosmos(best)).Should().EndWith("WHERE ((c.id = @p0) OR (IS_DEFINED(c._etag) AND (IS_NULL(c.category) OR NOT IS_DEFINED(c.category))))");
            Plan(best).Should().Contain("ClrCursorFilter", "the disjunction is Calcite's to decide: " + Plan(best));
        }

        /// <summary>
        /// A disjunction with a negated compound branch is weakened branch by branch, the negated one to the negation of
        /// what makes its compound true.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="Rel.Convert.CosmosFilterSplitRule"/> weakens a disjunction branch by branch, and
        /// where one branch has no weakening it gave the disjunction whole to the walk that collects the
        /// paths a predicate needs — which descended into every branch and pushed <c>IS_DEFINED</c> of
        /// each path it found. A disjunction is true where one branch is, so a document lacking the
        /// other branches' paths belongs in the result.
        /// </para>
        /// <para>
        /// The first two are the predicates ternary logic partitioning found, written as <c>NOT φ</c>.
        /// Calcite's converter pushes the <c>NOT</c> down through the connectives above an <c>IN</c>, so
        /// each arrives as a disjunction one of whose branches is <c>NOT (… AND …)</c>, which has no
        /// weakening. Measured against the emulator, the first sent <c>WHERE (IS_DEFINED(c.tags) AND
        /// IS_DEFINED(c.metadata.sku))</c> and kept none of the seven documents its negation is true of;
        /// the second sent <c>WHERE (IS_DEFINED(c.tags[0]) AND IS_DEFINED(c.price))</c> and kept one.
        /// The third is the shape written directly: it sent <c>WHERE IS_DEFINED(c.price)</c> and lost the
        /// shoe with no price, for which the negated branch is true.
        /// </para>
        /// <para>
        /// The translator then pushed no presence for them; S weakens each negated branch to the negation of what makes
        /// its compound true — a defined price or name for the first; for the second, a document whose id is not above
        /// <c>'SPRINT'</c> or whose name is defined — so a document lacking the other branches' paths still passes. Since
        /// the switch (h15) the second's other branch, which needs a defined price, sent its element's comparison beside
        /// it, S reading an element's path (tighter); the first is written flat, each guard once, and the third's category
        /// guard once, where it was written twice (respellings). From h15b the element's tests read its raw value, which no
        /// row measured, so the filter beneath declined them and the second's branch sent its price alone (looser, RU);
        /// since <c>Calcite.ReadingsOfAnIndexAreAsOfAPath</c> measured that raw value as of a path holding the element, it
        /// sends the element's comparison beside the price again, h15's documents in S's spelling. The id's own null test,
        /// which the service's id never meets, and the third's guard order are respelled.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("NOT (((JSON_VALUE(c.\"DOC\", '$.tags') IN ('Road Runner', 'BIKES') OR JSON_VALUE(c.\"DOC\", '$.metadata.sku') <> 'SPRINT') AND ((CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) - 3E0) = 5E0 AND (CAST(JSON_VALUE(c.\"DOC\", '$.name') AS VARCHAR) || '!') > 'bikes')))",
            "WHERE ((IS_PRIMITIVE(c.tags) AND IS_DEFINED(c.tags) AND NOT IS_NULL(c.tags) AND (c.tags != @p0) AND (c.tags != @p1) AND (NOT (c.metadata.sku != @p2))) OR (NOT (NOT IS_DEFINED(c.name) AND NOT IS_DEFINED(c.price))))")]
        [InlineData("NOT ((((JSON_VALUE(c.\"DOC\", '$.name') || '!') = 'shoes' AND c.\"id\" > 'SPRINT') AND (JSON_VALUE(c.\"DOC\", '$.tags[0]') IN ('bikes', 'bikes') OR (CAST(JSON_VALUE(c.\"DOC\", '$.price') AS DOUBLE) + 1E0) NOT IN (5E0, 340E0))))",
            "WHERE ((IS_PRIMITIVE(c.tags[0]) AND IS_DEFINED(c.price) AND IS_DEFINED(c.tags[0]) AND NOT IS_NULL(c.tags[0]) AND (c.tags[0] != @p0)) OR (NOT ((c.id > @p1) AND NOT IS_DEFINED(c.name))))")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100 OR NOT (c.\"$.category\" = 'bikes' AND INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Sprint')",
            "WHERE ((c.price > @p0) OR (NOT (NOT IS_DEFINED(c.name) AND (IS_NULL(c.category) OR (c.category = @p1) OR NOT IS_DEFINED(c.category)))))")]
        public void ADisjunctionWithANegatedCompoundBranchIsWeakenedBranchByBranch(string predicate, string where)
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE " + predicate);
            var plan = Plan(best);

            Render(FindCosmos(best)).Should().EndWith(where);
            plan.Should().Contain("ClrCursorFilter", "the predicate is decided in process: " + plan);
        }

        /// <summary>
        /// A compound read as a value implies only what every one of its operands needs.
        /// </summary>
        /// <remarks>
        /// A comparison needs both of its operands, and a conjunction read as one of them is false where
        /// either conjunct is, whatever the other reads. Measured against the emulator, the first pushed
        /// <c>IS_DEFINED</c> of category, price and id and lost document 5, a shoe with no price whose
        /// conjunction is false and whose id is '5'; the second pushed category and price, and lost
        /// documents 5 and 7. What is left is the path the comparison's other side reads, which every
        /// document has. Compared with <c>FALSE</c>, since the switch (h15) the conjunction is read for its falsity and
        /// written exactly, the negation of where it may be other than false, which keeps document 5 as Calcite does.
        /// </remarks>
        [Fact]
        public void ACompoundReadAsAValueImpliesOnlyWhatEveryOperandNeeds()
        {
            var compared = Render(FindCosmos(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE (c.\"$.category\" = 'bikes' AND JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100) <> (c.\"id\" = '5')")));

            // What is left is the id, which the service states of every document: IS_DEFINED(c.id), which this pushed
            // before the oracle decided it true of every document, restricts nothing.
            compared.Should().NotContain("WHERE", "neither category nor price is implied, and id is defined everywhere: " + compared);

            var negated = Render(FindCosmos(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE (c.\"$.category\" = 'bikes' AND JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100) = FALSE")));

            negated.Should().Be("SELECT VALUE { \"id\": c.id } FROM products c WHERE (NOT (((c.category = @p0) OR IS_NULL(c.category) OR NOT IS_DEFINED(c.category)) AND (c.price > @p1)))",
                "the conjunction is false where either conjunct is");
        }

        /// <summary>
        /// The paths every branch of a disjunction needs are still implied.
        /// </summary>
        /// <remarks>
        /// The other side of the two above. A disjunction inside a branch implies the path both of its
        /// own branches read, so the conjunction around it pushes that beside its other path.
        /// </remarks>
        [Fact]
        public void APathEveryBranchNeedsIsStillImplied()
        {
            var sql = Render(FindCosmos(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100 OR " +
                "(INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Road Runner' AND (INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'X'))")));

            sql.Should().EndWith("WHERE ((c.price > @p0) OR (IS_DEFINED(c.metadata.sku) AND IS_DEFINED(c.name)))", "S writes a junction's members in the IR's order");
        }

        /// <summary>
        /// A path every branch reads is implied however each branch spells it.
        /// </summary>
        /// <remarks>
        /// The inner disjunction reads the category in both branches, once as the promoted column and
        /// once through the document. Matched by expression the two were different paths, the
        /// disjunction needed neither, and the weakening pushed <c>IS_DEFINED(c.name)</c> alone — sound,
        /// and less than it could. Matched by the path each resolves to, the category is needed too; and S, reading
        /// both spellings as one path, writes the inner disjunction itself, which is exact.
        /// </remarks>
        [Fact]
        public void APathEveryBranchNeedsIsImpliedHoweverEachSpellsIt()
        {
            var sql = Render(FindCosmos(PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 300 OR " +
                "(INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) <> 'Zzz' AND (c.\"$.category\" = 'bikes' OR JSON_VALUE(c.\"DOC\", '$.category') = 'shoes'))")));

            sql.Should().EndWith("WHERE ((c.price > @p0) OR (IS_DEFINED(c.name) AND ((c.category = @p1) OR (c.category = @p2))))");
        }

        /// <summary>
        /// A negated compound, or one compared with <c>TRUE</c> or <c>FALSE</c>, is read for its truth or
        /// for its falsity, and implies what that needs.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A disjunction is false only where every branch is, so false it needs what any branch does; a
        /// conjunction is true only where every conjunct is. A <c>NOT</c> swaps the two, and so does a
        /// comparison with <c>FALSE</c>. Each of these pushed nothing before: a negated compound needed
        /// nothing, and a compared one only what its operands need as values, which for a compound is
        /// the little every operand needs. Each now pushes both paths, and each agrees with Calcite on
        /// the emulator, as the differential corpus says.
        /// </para>
        /// <para>
        /// The last is the conjunction's falsity, which is what every conjunct needs to be false: both
        /// read the name, so the name is needed and nothing else.
        /// </para>
        /// <para>
        /// S reads a negated compound for its truth or falsity too, and weakens it more tightly: the category's own
        /// exact form where the translator kept its presence. Since the switch (h15) the loader reads a compound compared
        /// with <c>TRUE</c> or <c>FALSE</c>, or unequal to <c>FALSE</c>, as Calcite defines it, the compound or its
        /// negation, and S weakens it so. One unequal to <c>TRUE</c> it reads no reading of, so S proves nothing of the
        /// fifth, where the translator pushed both paths: what is left of O7's listed loss 3. RU, never rows. Since h15b
        /// the category's null test is written over its accessor re-typed <c>ANY</c>, read back first (a respelling).
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("NOT (c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2')",
            "WHERE (NOT (IS_NULL(c.category) OR (c.category = @p0) OR NOT IS_DEFINED(c.category) OR NOT IS_DEFINED(c.metadata.sku)))")]
        [InlineData("NOT (NOT (c.\"$.category\" = 'bikes' AND INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2'))", "WHERE ((c.category = @p0) AND IS_DEFINED(c.metadata.sku))")]
        [InlineData("(c.\"$.category\" = 'bikes' AND INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2') = TRUE", "WHERE ((c.category = @p0) AND IS_DEFINED(c.metadata.sku))")]
        [InlineData("(c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2') = FALSE",
            "WHERE (NOT (IS_NULL(c.category) OR (c.category = @p0) OR NOT IS_DEFINED(c.category) OR NOT IS_DEFINED(c.metadata.sku)))")]
        [InlineData("(c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2') <> TRUE", null)]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100 OR NOT ((c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2') <> FALSE)",
            "WHERE ((c.price > @p0) OR (NOT (IS_NULL(c.category) OR (c.category = @p1) OR NOT IS_DEFINED(c.category) OR NOT IS_DEFINED(c.metadata.sku))))")]
        [InlineData("JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100 OR NOT (INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Sprint' AND INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) > 'A')", "WHERE (IS_DEFINED(c.name) OR (c.price > @p0))")]
        public void ACompoundIsReadForItsTruthOrItsFalsity(string predicate, string? where)
        {
            var sql = Render(FindCosmos(PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE " + predicate)));

            if (where is null)
                sql.Should().NotContain("WHERE", "a compound unequal to TRUE is opaque to S: " + sql);
            else
                sql.Should().EndWith(where);
        }

        /// <summary>
        /// A disjunction inside a conjunction inside a disjunction is weakened branch by branch, however a host's rules
        /// have rewritten the negations around it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Review's probe, written as a double negation. A host that reduces expressions folds the
        /// <c>NOT (NOT …)</c> away, and before bbb7a61 the walk then read the inner disjunction as
        /// needing every branch: measured against the emulator, it pushed <c>IS_DEFINED</c> of the
        /// name, the category and the sku, and kept two of the five documents it is true of. The
        /// category and the sku are each read by one branch only, so what the branch needs is the name.
        /// </para>
        /// <para>
        /// Pinned both ways: as written, through the host's rules this harness registers, and folded,
        /// which is the form the reducing rule hands the split rule. S weakens the inner disjunction itself — the
        /// category's exact form or the sku's presence — beside the name's, where the translator kept the name alone.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("NOT (NOT (c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2'))", true)]
        [InlineData("(c.\"$.category\" = 'shoes' OR INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) = 'B-2')", false)]
        public void ADisjunctionInsideAConjunctionInsideADisjunctionIsWeakenedBranchByBranch(string inner, bool hostRewrites)
        {
            var best = PlanToAsync(
                "SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 100 OR " +
                "(INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) <> 'Zzz' AND " + inner + ")",
                hostRewrites);

            Render(FindCosmos(best)).Should().EndWith("WHERE ((c.price > @p0) OR (IS_DEFINED(c.name) AND ((c.category = @p1) OR IS_DEFINED(c.metadata.sku))))");
        }

        /// <summary>
        /// A null test Calcite has folded into a <c>SEARCH</c> is still a null test, and is not
        /// weakened.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A host running Calcite's own rules simplifies the filter it moves beneath a projection, and
        /// <c>n IS NULL OR n = 'B-2'</c> comes out as <c>SEARCH(INITCAP(sku), Sarg['B-2'; NULL AS
        /// TRUE])</c>. Written apart, the null test kept the disjunction from being weakened; folded,
        /// the split rule read the <c>SEARCH</c> as a comparison that needs its path, and pushed
        /// <c>IS_DEFINED(c.metadata.sku)</c> under a predicate true of all seven products, where only
        /// one has a sku.
        /// </para>
        /// <para>
        /// Only through the host's rules: this harness without them, and the differential corpus,
        /// hand the split rule the disjunction as written. Declined, the folded form wins nothing, and
        /// the plan the planner keeps is the one over the disjunction as written.
        /// </para>
        /// </remarks>
        [Fact]
        public void ANullTestFoldedIntoASearchIsNotWeakened()
        {
            var best = PlanToAsync(
                "SELECT p.\"id\" FROM (SELECT c.\"id\", INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) AS \"n\" FROM products AS c) AS p WHERE p.\"n\" IS NULL OR p.\"n\" = 'B-2'",
                hostRewrites: true);

            var sql = Render(FindCosmos(best));

            sql.Should().NotContain("IS_DEFINED", "the folded null test is true where the path is absent: " + sql);
        }

        /// <summary>
        /// A call that answers a value over a null is not read through, and implies nothing about the
        /// paths beneath it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The walk that collects the paths a predicate needs descended into every operator but the
        /// connectives, on the premise that each answers null for a null. A constructor does not: an
        /// array or a map holding a null is not null, so a comparison over its cardinality or over an
        /// element it also holds is true with the path absent. Measured against the emulator, the
        /// first pushed <c>WHERE IS_DEFINED(c.metadata.sku)</c> and kept one of the seven documents it
        /// is true of. <c>CONCAT_WS</c> and <c>ARRAY_CONTAINS</c>, which lost rows the same way, are
        /// library functions this harness does not register; the differential corpus has them.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("CARDINALITY(ARRAY[INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku'))]) = 1")]
        [InlineData("ARRAY[INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')), 'x'][2] = 'x'")]
        [InlineData("CARDINALITY(MAP['k', INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku'))]) = 1")]
        public void ACallThatAnswersAValueOverANullImpliesNoPresence(string predicate)
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE " + predicate);
            var sql = Render(FindCosmos(best));

            sql.Should().NotContain("IS_DEFINED", "the call is not null where the path beneath it is absent: " + sql);
        }

        /// <summary>
        /// A function that is null for a null is still read through to the path it reads.
        /// </summary>
        /// <remarks>
        /// The other side of the one above. Calcite classifies none of these — each reports
        /// <see cref="Strong.Policy.AS_IS"/> — so each is one <c>Calcite.ListedFunctionsAreNullOverANullOperand</c>
        /// names, measured in process to answer null over a path no document has. The last is an accessor over a
        /// scalar rendering, which addresses no path of its own and is null where the rendering it parses is; the IR
        /// reads the nested accessor as opaque, so S proves no presence beneath it, where the translator pushed the
        /// name's: an O7 listed loss (J's presence unproven to S). RU, never rows.
        /// </remarks>
        [Theory]
        [InlineData("REPLACE(INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')), 'B', 'C') = 'C-2'", "c.metadata.sku")]
        [InlineData("POSITION('-' IN INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku'))) = 2", "c.metadata.sku")]
        [InlineData("CHAR_LENGTH(SUBSTRING(INITCAP(JSON_VALUE(c.\"DOC\", '$.metadata.sku')) FROM 2)) = 2", "c.metadata.sku")]
        [InlineData("INITCAP(JSON_VALUE(JSON_VALUE(c.\"DOC\", '$.name'), '$')) = 'Sprint'", null)]
        public void AFunctionNullForANullStillImpliesThePathItReads(string predicate, string? path)
        {
            var best = PlanToAsync("SELECT c.\"id\" FROM products AS c WHERE " + predicate);
            var sql = Render(FindCosmos(best));

            if (path is null)
                sql.Should().NotContain("WHERE", "S proves nothing beneath an opaque accessor: " + sql);
            else
                sql.Should().EndWith($"WHERE IS_DEFINED({path})");
        }

        /// <summary>
        /// A sort above a pushed aggregate stays in Calcite, and the aggregate still pushes.
        /// </summary>
        /// <remarks>
        /// Cosmos rejects <c>GROUP BY</c> and <c>ORDER BY</c> in one statement. <c>CosmosSort</c>
        /// refuses the combination when it renders, but refusing only there is too late — the rule
        /// would already have produced a node the planner cannot implement, which fails rather than
        /// planning something slower. Declining in the rule is also the better plan: the sort then runs
        /// over one row per group instead of over the container.
        /// </remarks>
        [Fact]
        public void ASortAboveAPushedAggregateStaysInCalcite()
        {
            var best = PlanToAsync("SELECT c.\"$.category\", COUNT(*) FROM products AS c GROUP BY c.\"$.category\" ORDER BY c.\"$.category\"");
            var plan = Plan(best);

            plan.Should().Contain("CosmosAggregate", "the grouping is still worth pushing: " + plan);
            plan.Should().NotContain("CosmosSort", "Cosmos will not take ORDER BY alongside GROUP BY: " + plan);
        }

        /// <summary>
        /// The same split applies to a filter sitting above a projection.
        /// </summary>
        /// <remarks>
        /// The argument does not depend on what the filter sits on — dropping a conjunct only ever
        /// weakens, so the service discards nothing the full predicate would have kept. The rule used
        /// to match a filter directly over the scan and nothing else, which meant a projection between
        /// the two cost the whole pushdown rather than the untranslatable half of it.
        /// </remarks>
        [Fact]
        public void APredicateAboveAProjectionIsSplitToo()
        {
            var best = PlanToAsync(
                "SELECT * FROM (SELECT c.\"$.category\" AS cat, c.\"id\" AS ident FROM products AS c) AS t " +
                "WHERE t.cat = 'bikes' AND INITCAP(t.ident) = 'X'");

            var plan = Plan(best);

            plan.Should().Contain("CosmosFilter");
            plan.Should().Contain("INITCAP");
        }

        /// <remarks>
        /// The pushed half carries the renderable conjunct and whatever the other one implies, never
        /// the other one itself. <c>INITCAP</c> has no Cosmos form, so it stays above and is rechecked;
        /// that it is a comparison at all says the path it reads is defined, and that much the service
        /// can apply — over a path no document is sure to hold. Over <c>id</c>, which the service holds
        /// of every document, the implication restricts nothing and the oracle drops it. The partition
        /// key is still recovered from the conjunct that pins it.
        /// </remarks>
        [Fact]
        public void ThePushedHalfCarriesTheRenderableConjunctAndWhatTheOtherImplies()
        {
            var query = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'X'")));
            query.Sql.Should().Contain("(c.category = @p0)");
            query.Sql.Should().Contain("IS_DEFINED(c.name)");
            query.Sql.Should().NotContain("INITCAP");
            query.PartitionKeyValues.Should().Equal("bikes");

            var overId = Query(FindCosmos(PlanToAsync("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND INITCAP(c.\"id\") = 'X'")));
            overId.Sql.Should().Contain("(c.category = @p0)");
            overId.Sql.Should().NotContain("IS_DEFINED", "every document has an id");
            overId.PartitionKeyValues.Should().Equal("bikes");
        }

        /// <remarks>
        /// A wholly renderable predicate is not split; there is nothing to leave behind.
        /// </remarks>
        [Fact]
        public void AWhollyRenderablePredicateIsNotSplit()
        {
            var best = PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes' AND c.\"id\" = 'x'");

            Plan(best).Split("CosmosFilter").Length.Should().Be(2);
        }

        // ── Stacked filters and site W (h15) ──────────────────────────────────────

        const string StackedView = "SELECT t.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') AS \"n\" FROM products AS c WHERE c.\"$.category\" = 'bikes') AS t WHERE ";

        /// <summary>
        /// A filter stacked onto a <c>WHERE</c> is conjoined into it, and the service then reads its form over the documents
        /// that <c>WHERE</c> excludes as well: so it is folded in only where S proved every conjunct of it, whose form never
        /// fails on a document of the scan (h15, <see cref="CosmosClauses.Where"/>). A view's filter and a comparison above
        /// it S proved are both the service's; a parameter's, which the translator writes and nothing proves failure-free,
        /// stays in process above the view's, and what goes down above the view's is S's weakening of it, which S proved.
        /// </summary>
        [Fact]
        public void AFilterStackedOnAWhereIsFoldedOnlyWhereSProvedIt()
        {
            var proved = PlanToCosmos(StackedView + "t.\"n\" = 'Kickstand'");
            Plan(proved).Split("CosmosFilter").Length.Should().Be(3, "both filters reach the service: " + Plan(proved));
            Query(proved).Sql.Should().Contain("c.category = @p").And.Contain("c.name = @p");

            var parameter = PlanToAsync(StackedView + "t.\"n\" = ?");
            Plan(parameter).Should().Contain("ClrCursorFilter(condition=[=($1, ?0)])", "the parameter's filter is Calcite's to apply: " + Plan(parameter));
            Render(FindCosmos(parameter)).Should().Contain("c.category = @p").And.Contain("IS_DEFINED(c.name)").And.NotContain("c.name = @p");
        }

        /// <summary>
        /// Site W ends (h15): the split rule pushes, of S's weakening of a residual conjunct, what the filter it splits off
        /// admits through S, and of a member that filter declines, S's weakening there in its turn; the rest is dropped,
        /// not kept in process. So the filter split off is admitted whole, and split again it pushes no conjunct it did not
        /// hold; and a weakening of which only part was pushed is not pushed again, all of it applied beneath. An element's
        /// comparison, a case fold, a call S reads no reading of, and a <c>RETURNING DECIMAL</c> comparison, whose weakening's
        /// <c>CASE</c> the filter beneath declines and whose weaker form it admits — pushed under itself for ever, the filter
        /// left above asking the same weakening, until the rule asked whether what was admitted of it is applied — planned
        /// under a host's rewrites too; the planner matches the rule a bounded number of times.
        /// </summary>
        [Theory]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.tags[0]') < 'm'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE UPPER(JSON_VALUE(c.\"DOC\", '$.name')) LIKE '%STEEL%'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Kickstand' AND JSON_VALUE(c.\"DOC\", '$.price' RETURNING INTEGER) > 10")]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.name') AS \"n\" FROM products AS c WHERE INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'A') AS t WHERE INITCAP(t.\"n\") > 'B'")]
        [InlineData("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.price' RETURNING DECIMAL) = 30")]
        public void AWeakeningItsFilterDoesNotAdmitIsPushedNoFurther(string sql)
        {
            var logical = PlanLogical(sql);
            foreach (var filter in Filters(logical))
            {
                var (pushable, residual) = Adapter.Rel.Convert.CosmosFilterSplitRule.Split(filter, _table.Container);
                if (pushable.Count == 0 || residual.Count == 0)
                    continue;

                // The filter the rule splits off, as onMatch builds it, split again: whatever it does not admit stays
                // residual in it, and nothing it pushes is a conjunct it did not already hold.
                var inner = filter.copy(filter.getTraitSet(), filter.getInput(), org.apache.calcite.rex.RexUtil.composeConjunction(filter.getCluster().getRexBuilder(), Java(pushable)));
                var held = CosmosFilterStatement.ConjunctsOf(inner.getCondition());
                var again = Adapter.Rel.Convert.CosmosFilterSplitRule.Split(inner, _table.Container);
                TestContext.Current.TestOutputHelper?.WriteLine($"{filter.getCondition()}: pushes {string.Join(", ", pushable)}; split again pushes {string.Join(", ", again.Pushable)}, leaves {string.Join(", ", again.Residual)}");
                again.Pushable.Should().OnlyContain(p => held.Contains(p), "a weakening the filter does not admit is pushed no further");

                // The filter left above, split over what was split off, and again over what that pushes, as the planner
                // matches it: it stops pushing once what it pushes is applied beneath.
                var (input, above) = (inner, residual);
                for (var round = 0; ; round++)
                {
                    round.Should().BeLessThan(4, "the filter left above stops pushing: " + filter.getCondition());
                    var outer = filter.copy(filter.getTraitSet(), input, org.apache.calcite.rex.RexUtil.composeConjunction(filter.getCluster().getRexBuilder(), Java(above)));
                    var next = Adapter.Rel.Convert.CosmosFilterSplitRule.Split(outer, _table.Container);
                    if (next.Pushable.Count == 0 || next.Residual.Count == 0)
                        break;

                    TestContext.Current.TestOutputHelper?.WriteLine($"  round {round} pushes {string.Join(", ", next.Pushable)}");
                    input = filter.copy(filter.getTraitSet(), input, org.apache.calcite.rex.RexUtil.composeConjunction(filter.getCluster().getRexBuilder(), Java(next.Pushable)));
                    above = next.Residual;
                }
            }

            foreach (var rewrites in new[] { false, true })
            {
                var matches = new SplitMatches();
                var best = PlanToAsync(sql, hostRewrites: rewrites, reduce: false, matches);
                TestContext.Current.TestOutputHelper?.WriteLine($"host rewrites {rewrites}: the split rule matched {matches.Attempted} times: {Plan(best)}");
                matches.Attempted.Should().BeLessThan(64, "the split rule ends");
            }

            static java.util.List Java(System.Collections.Generic.IEnumerable<RexNode> nodes)
            {
                var list = new java.util.ArrayList();
                foreach (var node in nodes)
                    list.add(node);
                return list;
            }
        }

        /// <summary>Every logical filter of a tree.</summary>
        static System.Collections.Generic.IEnumerable<org.apache.calcite.rel.core.Filter> Filters(RelNode node)
        {
            if (node is org.apache.calcite.rel.core.Filter filter)
                yield return filter;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                foreach (var below in Filters((RelNode)inputs.get(i)))
                    yield return below;
        }

        /// <summary>
        /// What a filter beneath a projection applies is read through its own rows. Over a view's projection the filter above
        /// has no filter beneath it over its own rows, and the view's filter applies both its conjuncts to every row the
        /// projection returns: each is read beside the relation it reads, the projection's input, and that relation's
        /// binding, the scan's; and the null test, whose document the view carries, is also written over the view's columns,
        /// over the rows the view returns, which the filter above reads, where the category, which the view drops, is not. So
        /// the weakening of the filter above, the name's definedness, which the view's null test of the same text implies,
        /// is applied there, and is not without what is read beneath the projection.
        /// </summary>
        [Fact]
        public void WhatAFilterBeneathAProjectionAppliesIsReadThroughItsOwnRows()
        {
            var logical = PlanLogical("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.name') IS NOT NULL AND c.\"$.category\" = 'bikes') AS t WHERE UPPER(JSON_VALUE(t.\"DOC\", '$.name')) LIKE '%STEEL%'");
            var filter = Filters(logical).Single(f => f.getCondition().toString().Contains("UPPER"));
            var view = filter.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>("the filter above reads the view's projection").Subject;
            var viewFilter = Filters(view).Single();

            var (own, over, across) = Adapter.Rel.Convert.CosmosFilterSplitRule.AlreadyApplied(filter.getInput());
            TestContext.Current.TestOutputHelper?.WriteLine($"own: {string.Join(" | ", own)}");
            TestContext.Current.TestOutputHelper?.WriteLine($"over: {string.Join(" | ", over)}");
            foreach (var b in across)
                TestContext.Current.TestOutputHelper?.WriteLine($"across: {b.Conjunct} over [{string.Join(", ", b.Fields.Select(f => f?.ToString() ?? "-"))}]");

            own.Should().BeEmpty("no filter beneath the filter above reads its rows");
            var beneathTheView = across.Where(b => ReferenceEquals(b.Relation, view.getInput())).ToList();
            beneathTheView.Select(b => b.Conjunct).Should().Equal(CosmosFilterStatement.ConjunctsOf(viewFilter.getCondition()), "the view's filter applies both its conjuncts, each over the relation it reads, the projection's input");

            CosmosImplementor.TryBindOutput(view.getInput(), out var beneathFields, out var beneathReadings, out _).Should().BeTrue();
            string.Join(", ", beneathFields.Select(f => f?.ToString() ?? "-")).Should().Be("c, c.id, c._ts, c._etag, c.category", "the rows the view's filter reads are the scan's");
            beneathTheView.Should().OnlyContain(b => b.Fields.SequenceEqual(beneathFields) && b.Readings.SequenceEqual(beneathReadings), "each beside that relation's binding");

            over.Select(c => c.ToString()).Should().Equal(["IS NOT NULL(JSON_VALUE($1, '$.name'))"], "the null test written over the view's columns, over the rows the filter above reads; the view carries the document it reads, and drops the category");
            across.Should().HaveCount(2, "nothing else is read beneath the view");

            CosmosImplementor.TryBindOutput(filter.getInput(), out var fields, out var readings, out _).Should().BeTrue();
            var statement = CosmosFilterStatement.Of(filter.getCondition(), fields, readings, _table.Container, filter.getCluster().getRexBuilder());
            var weakening = statement.WeakeningOf(0).Rex;
            weakening.Should().NotBeNull("S weakens a case fold of the name to its definedness");
            weakening!.ToString().Should().Be("IS_DEFINED(JSON_VALUE($1, '$.name'))");
            statement.IsApplied(weakening, own).Should().BeFalse("without what is read beneath the projection, nothing applies it");
            statement.IsApplied(weakening, own, across).Should().BeTrue("the view's null test of the same text implies it, read over the scan");
            statement.IsApplied(weakening, [.. own, .. over]).Should().BeTrue("and read over the view's columns");
        }

        /// <summary>
        /// A conjunct beneath a view that the view's columns carry is written over them and read as the statement reads its own
        /// conjuncts, so that one node the loader cannot read is one term above the view and beneath it. The view's filter
        /// applies a case fold the filter above repeats over the view's columns; written over those columns it is that very
        /// conjunct, among what <c>AlreadyApplied</c> returns over the filter's own rows and not beside a relation of its own,
        /// and read through the statement's loading the case fold above is applied. Read through a reader of its own relation,
        /// as any conjunct beneath a projection is, the same node was a second opaque term, and the case fold was not applied.
        /// </summary>
        [Fact]
        public void AConjunctBeneathAViewWrittenOverItsColumnsIsReadAsTheStatementsOwn()
        {
            var logical = PlanLogical("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM products AS c WHERE INITCAP(JSON_VALUE(c.\"DOC\", '$.name')) = 'Steel') AS t WHERE INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel' AND UPPER(JSON_VALUE(t.\"DOC\", '$.region')) LIKE '%N%'");
            var filter = Filters(logical).Single(f => f.getCondition().toString().Contains("UPPER"));
            filter.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>("the filter above reads the view's projection");
            var fold = CosmosFilterStatement.ConjunctsOf(filter.getCondition()).Single(c => c.toString().Contains("INITCAP"));

            var (own, over, across) = Adapter.Rel.Convert.CosmosFilterSplitRule.AlreadyApplied(filter.getInput());
            TestContext.Current.TestOutputHelper?.WriteLine($"own: {string.Join(" | ", own)}; over: {string.Join(" | ", over)}");

            own.Should().BeEmpty("no filter beneath the filter above reads its rows");
            over.Should().Equal([fold], "the view's case fold, written over the view's columns, is the conjunct above");
            across.Should().NotContain(b => ReferenceEquals(b.Relation, filter.getInput()), "what is over the filter's own rows has no relation of its own");

            CosmosImplementor.TryBindOutput(filter.getInput(), out var fields, out var readings, out _).Should().BeTrue();
            var statement = CosmosFilterStatement.Of(filter.getCondition(), fields, readings, _table.Container, filter.getCluster().getRexBuilder());
            statement.IsApplied(fold, [.. own, .. over], across).Should().BeTrue("one node over the statement's rows is one term");
            statement.IsApplied(fold, own, [.. across, new CosmosFilterStatement.BoundConjunct(fold, filter.getInput(), fields, readings)])
                .Should().BeFalse("beside a relation of its own, read through a reader that is never the statement's, the same node is a second term");
        }

        /// <summary>
        /// A split over a projection the transpose will not carry pushes the conjuncts it admits alone. The view computes
        /// <c>INITCAP</c>, which no statement holds, so the half split off over it reaches the service only by the transpose,
        /// and an 80-way <c>LIKE</c> of the view's column, read through the view's expressions, grows past the transpose's
        /// bloat: a half holding it beside S's weakening of the case fold above would be the service's form in a filter only
        /// Calcite can evaluate. Planned as the harness plans for a host, with what the split rule registers recorded before
        /// Volcano takes it: over that view one half holds the disjunction and no service form; every half holding the
        /// service's form reaches the service, as <c>Reaches</c> asks it of the half; and no filter Calcite evaluates in the
        /// plan chosen holds the service's form.
        /// </summary>
        [Fact]
        public void ASplitOverAProjectionTheTransposeWillNotCarryPushesTheAdmittedConjunctsAlone()
        {
            var sql = "SELECT t.\"ic\" FROM (SELECT c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.a') AS \"a\", INITCAP(JSON_VALUE(c.\"DOC\", '$.region')) AS \"ic\" FROM products AS c) AS t WHERE ("
                + string.Join(" OR ", Enumerable.Range(1, 80).Select(i => $"t.\"a\" LIKE 'w{i}%'")) + ") AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";

            // As the harness's PlanToAsync plans it, the recorder added first.
            var harness = new Corpus.PlannerHarness();
            var convention = harness.Tables["products"].Convention;
            var productions = new SplitProductions();
            var logical = harness.ToLogical(sql);
            var planner = (VolcanoPlanner)logical.getCluster().getPlanner();
            planner.addListener(productions);
            harness.AddCosmosRules(planner);
            Corpus.PlannerHarness.AddAsyncRules(planner);
            planner.setRoot(planner.changeTraits(logical, logical.getTraitSet().replace(Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorConvention.Instance).simplify()));
            var best = planner.findBestExp();

            var halves = productions.Halves.Select(half => (
                OverTheView: CosmosPlanMembers.Of(half.getInput()).OfType<org.apache.calcite.rel.core.Project>().Any(ComputesInitcap),
                Likes: Likes(half.getCondition()),
                ServiceForm: CosmosOperators.HoldsServiceForm(half.getCondition()),
                Reaches: Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, half.getInput(), CosmosPlanMembers.NewSeen(), half.getCondition()))).ToList();
            foreach (var half in halves)
                TestContext.Current.TestOutputHelper?.WriteLine($"half over {(half.OverTheView ? "the view computing INITCAP" : "another input")}: LIKEs {half.Likes}, service form {half.ServiceForm}, reaches {half.Reaches}");
            TestContext.Current.TestOutputHelper?.WriteLine(Plan(best));

            halves.Where(half => half.OverTheView && half.Likes == 80).Should().ContainSingle("the split over the view pushes the disjunction it admits")
                .Which.ServiceForm.Should().BeFalse("nothing carries a half holding a weakening beneath a view the transpose will not cross");
            halves.Where(half => half.ServiceForm).Should().OnlyContain(half => half.Reaches, "a half holding the service's form is one that reaches the service");

            var inProcess = Filters(best).Where(filter => filter is not CosmosRel).ToList();
            inProcess.Should().NotBeEmpty("the case fold is Calcite's to evaluate: " + Plan(best));
            inProcess.Should().NotContain(filter => CosmosOperators.HoldsServiceForm(filter.getCondition()), "Calcite has no body for the service's form: " + Plan(best));

            static bool ComputesInitcap(org.apache.calcite.rel.core.Project project)
            {
                var projects = project.getProjects();
                for (var i = 0; i < projects.size(); i++)
                    if (RexUtil.findOperatorCall(SqlStdOperatorTable.INITCAP, (RexNode)projects.get(i)) is not null)
                        return true;

                return false;
            }

            static int Likes(RexNode node)
            {
                if (node is not RexCall call)
                    return 0;

                var count = call.getKind() == org.apache.calcite.sql.SqlKind.LIKE ? 1 : 0;
                var operands = call.getOperands();
                for (var i = 0; i < operands.size(); i++)
                    count += Likes((RexNode)operands.get(i));

                return count;
            }
        }

        /// <summary>
        /// Under a host's rewrites, a split over a projection the transpose will not carry pushes nothing holding the service's
        /// form that reaches nothing, the conjuncts it admits included. The host's filter merge brings a split's weakening
        /// into a condition beside the conjunct it weakens, where it is admitted as the condition's own, and pushed with the
        /// 80-way <c>LIKE</c> over the view computing <c>INITCAP</c> it grew past the transpose's bloat as the half did: a
        /// filter holding the service's form that only Calcite could evaluate, kept out of the plan chosen by the cost model
        /// alone. Planned with the host's rewrites, with what the split rule registers recorded before Volcano takes it: every
        /// half holding the service's form reaches the service, as <c>Reaches</c> asks it of the half, and no filter Calcite
        /// evaluates in the plan chosen holds the service's form.
        /// </summary>
        [Theory]
        [InlineData(80, false)]
        [InlineData(80, true)]
        [InlineData(60, false)]
        [InlineData(60, true)]
        public void UnderAHostsRewritesASplitPushesNoServiceFormTheTransposeWillNotCarry(int ways, bool reduce)
        {
            var sql = "SELECT t.\"ic\" FROM (SELECT c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.a') AS \"a\", INITCAP(JSON_VALUE(c.\"DOC\", '$.region')) AS \"ic\" FROM products AS c) AS t WHERE ("
                + string.Join(" OR ", Enumerable.Range(1, ways).Select(i => $"t.\"a\" LIKE 'w{i}%'")) + ") AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";

            var productions = new SplitProductions();
            var best = PlanToAsync(sql, hostRewrites: true, reduce, productions);

            var halves = productions.Halves.Select(half => (
                Condition: half.getCondition(),
                ServiceForm: CosmosOperators.HoldsServiceForm(half.getCondition()),
                Reaches: Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(_table.Convention, half.getInput(), CosmosPlanMembers.NewSeen(), half.getCondition()))).ToList();
            foreach (var half in halves)
                TestContext.Current.TestOutputHelper?.WriteLine($"half: service form {half.ServiceForm}, reaches {half.Reaches}: {half.Condition.toString().Length} characters");
            TestContext.Current.TestOutputHelper?.WriteLine(Plan(best));

            halves.Should().Contain(half => half.ServiceForm == false, "the split over the view pushes the disjunction it admits");
            halves.Where(half => half.ServiceForm).Should().OnlyContain(half => half.Reaches, "a half holding the service's form is one that reaches the service");

            var inProcess = Filters(best).Where(filter => filter is not CosmosRel).ToList();
            inProcess.Should().NotContain(filter => CosmosOperators.HoldsServiceForm(filter.getCondition()), "Calcite has no body for the service's form: " + Plan(best));
        }

        /// <summary>
        /// A half over a filter the filter rule converts, over a projection the transpose will not carry it past, does not
        /// reach the service. The view computing <c>INITCAP</c> is filtered by a comparison that renders, and the filter
        /// above reads it through a second view: the half S's weakening rides in, beside the 80-way <c>LIKE</c> of the view's
        /// column, sits over the filter as over its input, and read through the first view's expressions it grows past the
        /// transpose's bloat. Asked of the half at the projection beneath the filter, as at a projection the half sits over,
        /// it reaches nothing; asked without it, any filter over the subtree can.
        /// </summary>
        [Fact]
        public void AHalfOverAFilterOverAProjectionIsAskedOfTheTransposeBeneathIt()
        {
            var sql = "SELECT u.\"ic\" FROM (SELECT t.\"DOC\", t.\"a\", t.\"ic\" FROM (SELECT c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.a') AS \"a\", INITCAP(JSON_VALUE(c.\"DOC\", '$.region')) AS \"ic\" FROM products AS c) AS t "
                + "WHERE JSON_VALUE(t.\"DOC\", '$.type') = 'Park') AS u WHERE ("
                + string.Join(" OR ", Enumerable.Range(1, 80).Select(i => $"u.\"a\" LIKE 'w{i}%'")) + ") AND INITCAP(JSON_VALUE(u.\"DOC\", '$.name')) = 'Steel'";

            var harness = new Corpus.PlannerHarness();
            var convention = harness.Tables["products"].Convention;
            var logical = harness.ToLogical(sql);
            var filter = Filters(logical).Single(f => f.getCondition().toString().Contains("LIKE"));
            var beneath = Filters(filter.getInput()).Should().ContainSingle("the view's comparison filters the view computing INITCAP").Subject;
            beneath.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>("beneath the filter is the projection the transpose must cross");

            var (pushable, residual) = Adapter.Rel.Convert.CosmosFilterSplitRule.Split(filter, harness.Tables["products"].Container);
            var rex = filter.getCluster().getRexBuilder();
            var list = new java.util.ArrayList();
            foreach (var conjunct in pushable)
                list.add(conjunct);
            var half = RexUtil.composeConjunction(rex, list);
            TestContext.Current.TestOutputHelper?.WriteLine($"pushable {pushable.Count}, residual {residual.Count}; the half holds the service's form: {CosmosOperators.HoldsServiceForm(half)}");

            CosmosOperators.HoldsServiceForm(half).Should().BeTrue("S's weakening of the case fold rides in the half beside the disjunction");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, filter.getInput(), CosmosPlanMembers.NewSeen()).Should().BeTrue("asked without the half, a filter over the subtree can reach the service");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, filter.getInput(), CosmosPlanMembers.NewSeen(), half).Should().BeFalse("the half, read through the view computing INITCAP beneath the filter, grows past the transpose's bloat");
        }

        /// <summary>
        /// A condition read through a projection is the one Calcite's transpose writes beneath it, each conjunct comparing a
        /// null written as its match writes it: copying the filter, as the rule the adapter registers does, or building it
        /// through the rule's builder, as a configuration that copies no filter does.
        /// </summary>
        /// <remarks>
        /// The transpose reads the condition through the projection's expressions, then writes each conjunct that compares a
        /// null literal as false, and takes away a cast of nullability alone, before it copies the filter beneath. Read
        /// without those two, a condition over a view's column projecting a null was asked of the filter rule as a comparison
        /// with the null, where the filter registered beneath holds <c>FALSE</c>. Configured to copy no filter, it builds one
        /// through its builder, which simplifies the condition again and builds no filter where it is true and the empty
        /// relation where it is false; asked of that configuration, the condition is that filter's, true or false. The rule
        /// <c>Transposed</c> asks is the one <c>CosmosRules</c> registers, so the configuration it reads is the one the
        /// planner runs.
        /// </remarks>
        [Theory]
        [InlineData("t.\"z\" = 'a'", true)]
        [InlineData("t.\"z\" = 'a' AND JSON_VALUE(t.\"DOC\", '$.name') = 'Steel'", true)]
        [InlineData("t.\"z\" = 'a' OR JSON_VALUE(t.\"DOC\", '$.name') = 'Steel'", true)]
        [InlineData("t.\"z\" IS NULL", true)]
        [InlineData("t.\"z\" = 'a'", false)]
        [InlineData("t.\"z\" = 'a' AND JSON_VALUE(t.\"DOC\", '$.name') = 'Steel'", false)]
        [InlineData("t.\"z\" = 'a' OR JSON_VALUE(t.\"DOC\", '$.name') = 'Steel'", false)]
        [InlineData("t.\"z\" IS NULL", false)]
        public void AConditionReadThroughAProjectionIsTheOneTheTransposeWritesBeneathIt(string condition, bool copyFilter)
        {
            var harness = new Corpus.PlannerHarness();
            var filter = Filters(harness.ToLogical($"SELECT t.\"DOC\" FROM (SELECT c.\"DOC\", CAST(NULL AS VARCHAR) AS \"z\" FROM products AS c) AS t WHERE {condition}")).Single();
            var project = filter.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            var rule = copyFilter
                ? org.apache.calcite.rel.rules.CoreRules.FILTER_PROJECT_TRANSPOSE
                : (org.apache.calcite.rel.rules.FilterProjectTransposeRule)org.apache.calcite.rel.rules.FilterProjectTransposeRule.Config.DEFAULT.withCopyFilter(false).toRule();

            var hep = new org.apache.calcite.plan.hep.HepPlanner(new org.apache.calcite.plan.hep.HepProgramBuilder().addRuleInstance(rule).build());
            hep.setRoot(org.apache.calcite.rel.logical.LogicalFilter.create(project, filter.getCondition()));
            var transposed = hep.findBestExp().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>("the transpose carries the filter beneath the projection").Subject;
            var rex = filter.getCluster().getRexBuilder();
            var beneath = transposed.getInput() switch
            {
                org.apache.calcite.rel.core.Filter written => written.getCondition(),
                org.apache.calcite.rel.core.Values values when values.getTuples().isEmpty() => rex.makeLiteral(false),
                org.apache.calcite.rel.core.TableScan => rex.makeLiteral(true),
                var other => throw new InvalidOperationException("the transpose wrote " + RelOptUtil.toString(other)),
            };

            Adapter.Rel.Convert.CosmosFilterSplitRule.TransposedBy(filter.getCondition(), project, rule).Should().Be(beneath, "the transpose writes {0} beneath", beneath);
            if (copyFilter)
            {
                CosmosRules.GetRules(harness.Tables["products"].Convention).Should().Contain(r => ReferenceEquals(r, org.apache.calcite.rel.rules.CoreRules.FILTER_PROJECT_TRANSPOSE),
                    "Transposed reads the configuration of the transpose the adapter registers");
                Adapter.Rel.Convert.CosmosFilterSplitRule.Transposed(filter.getCondition(), project).Should().Be(beneath, "the rule the adapter registers copies the filter");
            }
        }

        /// <summary>
        /// A half holding the service's form reaches the service only where the filter rule translates a filter of it where it
        /// lands, whatever the binding of the rows it sits over reads: over a member already part of a statement, the
        /// container's scan in its logical form, or a traversal. The half is the one a view's column holding an item of a map
        /// gave while that column was bound to the member's path: its equality beside the definedness of the name. Written
        /// beneath the view, or over a traversal of the container, it reads the item of the map, which the filter rule does not
        /// translate; the definedness alone it does.
        /// </summary>
        [Fact]
        public void AHalfReachesTheServiceOnlyWhereTheFilterRuleTranslatesItWhereItLands()
        {
            var harness = new Corpus.PlannerHarness();
            var convention = harness.Tables["products"].Convention;
            const string item = "JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>)['a']";
            const string fold = "INITCAP(JSON_VALUE({0}.\"DOC\", '$.name')) = 'Steel'";

            // Over the view: its scan is a member of a statement as the table makes it.
            var overView = Filters(harness.ToLogical($"SELECT t.\"DOC\" FROM (SELECT c.\"DOC\", {item} AS \"e\" FROM products AS c) AS t WHERE t.\"e\" = '5' OR " + string.Format(fold, "t"))).Single();
            var view = overView.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;
            var (half, defined) = BesideTheName(overView);
            CosmosOperators.HoldsServiceForm(half).Should().BeTrue("the definedness of the name is the service's form");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, view, CosmosPlanMembers.NewSeen(), defined).Should().BeTrue("the definedness alone is translated beneath the view");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, view, CosmosPlanMembers.NewSeen(), half).Should().BeFalse("beneath the view the half reads an item of a map");

            // The container's scan in its logical form, the half written beneath the view.
            var scan = view.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.TableScan>().Subject;
            var logical = org.apache.calcite.rel.logical.LogicalTableScan.create(scan.getCluster(), scan.getTable(), java.util.Collections.emptyList());
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, logical, CosmosPlanMembers.NewSeen(), RelOptUtil.pushPastProject(defined, view)).Should().BeTrue("the definedness alone is translated over the scan");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, logical, CosmosPlanMembers.NewSeen(), RelOptUtil.pushPastProject(half, view)).Should().BeFalse("over the scan the half reads an item of a map");

            // Over a traversal of the container, the same half written over the document; the projection naming the element
            // removed, as the planner removes it, so the unnest rule converts the traversal.
            var hep = new org.apache.calcite.plan.hep.HepPlanner(new org.apache.calcite.plan.hep.HepProgramBuilder().addRuleInstance(org.apache.calcite.rel.rules.CoreRules.PROJECT_REMOVE).build());
            hep.setRoot(harness.ToLogical($"SELECT c.\"id\" FROM products AS c, UNNEST(JSON_QUERY(c.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(t) WHERE {item} = '5' OR " + string.Format(fold, "c")));
            var overTraversal = Filters(hep.findBestExp()).Single();
            var traversal = overTraversal.getInput().Should().BeAssignableTo<org.apache.calcite.rel.core.Correlate>().Subject;
            var (crossed, definedCrossed) = BesideTheName(overTraversal);
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, traversal, CosmosPlanMembers.NewSeen(), definedCrossed).Should().BeTrue("the definedness alone is translated over the traversal");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Reaches(convention, traversal, CosmosPlanMembers.NewSeen(), crossed).Should().BeFalse("over the traversal the half reads an item of a map");

            // The filter's disjunction of a comparison and the case fold of the name, the fold weakened to the name's definedness.
            static (RexNode Half, RexNode Defined) BesideTheName(org.apache.calcite.rel.core.Filter filter)
            {
                var rex = filter.getCluster().getRexBuilder();
                var disjuncts = RelOptUtil.disjunctions(filter.getCondition()).toArray().Cast<RexNode>().ToList();
                var fold = disjuncts.Should().ContainSingle(d => RexUtil.findOperatorCall(SqlStdOperatorTable.INITCAP, d) != null).Subject;
                var comparison = disjuncts.Should().ContainSingle(d => ReferenceEquals(d, fold) == false).Subject;
                var initcap = (RexCall)RexUtil.findOperatorCall(SqlStdOperatorTable.INITCAP, fold)!;
                var defined = rex.makeCall(CosmosOperators.IsDefined, (RexNode)initcap.getOperands().get(0));
                return (rex.makeCall(SqlStdOperatorTable.OR, comparison, defined), defined);
            }
        }

        /// <summary>
        /// Where the split asks whether the project rule converts a projection, it answers as the rule does: over a view naming
        /// a field the target stores escaped, which the rule's conversion declines on the emulator alone, and over a projection
        /// holding a correlation, which its match declines, as its operand's translation of the column does too.
        /// </summary>
        /// <remarks>
        /// The split repeats those two declines (<c>CosmosFilterSplitRule.Converts</c>), since the rule's match and conversion
        /// are asked only by a planner's call; this holds the repeat to the rule. Each projection is planned alone to the
        /// convention: the project rule is added, and the scan's convention registers the rest of its rules when the planner
        /// meets the scan, none of which converts a projection into the convention, so the plan is in the convention exactly
        /// where the project rule converts it.
        /// </remarks>
        [Theory]
        [InlineData(CosmosServiceTarget.Azure, false)]
        [InlineData(CosmosServiceTarget.Emulator, false)]
        [InlineData(CosmosServiceTarget.Azure, true)]
        [InlineData(CosmosServiceTarget.Emulator, true)]
        public void TheSplitAsksWhetherTheProjectRuleConvertsAProjectionAsTheRuleAnswers(CosmosServiceTarget target, bool correlated)
        {
            var harness = new Corpus.PlannerHarness(null, target);
            var convention = harness.Tables["products"].Convention;
            var view = harness.ToLogical("SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.region') AS \"r﷐\" FROM products AS c")
                .Should().BeAssignableTo<org.apache.calcite.rel.core.Project>().Subject;

            var project = view;
            if (correlated)
            {
                var rex = view.getCluster().getRexBuilder();
                var input = view.getInput();
                var correlation = new org.apache.calcite.rel.core.CorrelationId(0);
                var projects = new java.util.ArrayList(view.getProjects());
                projects.add(rex.makeFieldAccess(rex.makeCorrel(input.getRowType(), correlation), 1));
                project = org.apache.calcite.rel.logical.LogicalProject.create(input, java.util.Collections.emptyList(), projects, java.util.Arrays.asList("id", "r", "k"), java.util.Collections.singleton(correlation));
            }

            var planner = (VolcanoPlanner)project.getCluster().getPlanner();
            planner.addRule(Adapter.Rel.Convert.CosmosProjectRule.Create(convention));
            planner.setRoot(planner.changeTraits(project, project.getTraitSet().replace(convention)));

            bool converted;
            try
            {
                converted = planner.findBestExp() is CosmosRel;
            }
            catch (RelOptPlanner.CannotPlanException)
            {
                converted = false;
            }

            converted.Should().Be(correlated == false && target == CosmosServiceTarget.Azure, "the rule declines a correlation, and an escaped name where the target stores it so");
            Adapter.Rel.Convert.CosmosFilterSplitRule.Converts(convention, project).Should().Be(converted, "the split asks the project rule as the rule answers");
        }

        /// <summary>
        /// A half stacked on a filter reaches the service only where the filter rule translates it onto that filter's
        /// <c>WHERE</c>. A filter over a filtered view, planned as the harness plans for a host, with no filter merge, then
        /// the calc pass a host runs: no filter Calcite evaluates in the plan chosen holds the service's form, and the plan
        /// implements.
        /// </summary>
        /// <remarks>
        /// The split over the view's projection builds the half of a <c>RETURNING REAL</c> comparison, which only the
        /// translator admits, beside the weakening of the case fold. Asked only whether the filter rule converts the view's
        /// filter and whether the half lands over the filter's input, it reached the service; but with no merge it sits on
        /// the filter, and onto a <c>WHERE</c> the filter rule folds only a statement that never fails there, so it stayed a
        /// filter Calcite evaluates holding <c>IS_DEFINED</c>, chosen by cost, and the plan failed to implement where
        /// <c>main</c> answers. The last two, a view passing every column up and one projecting the columns compared, failed
        /// on <c>main</c> too, by the half the split stacked on the view's filter.
        /// </remarks>
        [Theory]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.k') = 'a') AS t WHERE JSON_VALUE(t.\"DOC\", '$.n' RETURNING REAL) > 10 AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) > 'M'")]
        [InlineData("SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING REAL) AS \"r\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.k') = 'a') AS t WHERE t.\"r\" > 10 AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) > 'M' AND INITCAP(JSON_VALUE(t.\"DOC\", '$.region')) > 'M'")]
        [InlineData("SELECT t.\"id\" FROM (SELECT * FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.k') = 'a') AS t WHERE JSON_VALUE(t.\"DOC\", '$.n' RETURNING REAL) > 10 AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) > 'M' AND INITCAP(JSON_VALUE(t.\"DOC\", '$.region')) > 'M'")]
        [InlineData("SELECT t.\"id\", t.\"nm\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_VALUE(c.\"DOC\", '$.name') AS \"nm\", JSON_VALUE(c.\"DOC\", '$.n' RETURNING REAL) AS \"r\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.k') = 'a') AS t WHERE t.\"r\" > 10 AND INITCAP(t.\"nm\") > 'M'")]
        public void AHalfStackedOnAFilterReachesTheServiceOnlyWhereTheFilterRuleTranslatesItOntoThatWhere(string sql)
        {
            ImplementsWithNoServiceFormInProcess(new Corpus.PlannerHarness().PlanToAsync(sql));
        }

        /// <summary>
        /// A half stacked on a filter reaches the service only where that filter reaches it, with its own condition. A view's
        /// map column, filtered on an item of it beside a disjunction reading the column thirty times and a case fold, planned
        /// as the harness plans for a host, with no filter merge, then the calc pass a host runs: no filter Calcite evaluates
        /// in the plan chosen holds the service's form, and the plan implements.
        /// </summary>
        /// <remarks>
        /// The split over the view pushes the item's equality, which the filter rule translates over the view's binding. A
        /// projected map has no Cosmos form, so that filter reaches the service only by the transpose carrying it beneath the
        /// view, where it reads an item of a <c>JSON_QUERY</c>, which the filter rule does not translate; and the disjunction
        /// grows past the transpose's bloat, so nothing of the rest moves beneath the view. The split of the rest pushed the
        /// case fold's weakening onto the item's filter: asked whether the filter rule translates that filter, whether the
        /// half lands over the filter's input and whether it lands onto the filter, it reached the service, was chosen by
        /// cost, and stayed a filter Calcite evaluates holding <c>IS_DEFINED</c>, where <c>main</c> answers.
        /// </remarks>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AHalfStackedOnAFilterReachesTheServiceOnlyWhereThatFilterDoes(bool items)
        {
            ImplementsWithNoServiceFormInProcess(new Corpus.PlannerHarness().PlanToAsync(OnAnItemOfAViewsMap(items)));
        }

        /// <summary>
        /// A filter over a view's map column on an item of it, beside a disjunction reading the column thirty times, of its
        /// cardinality alone or of its cardinality and twenty-nine more items, and a case fold of the name.
        /// </summary>
        static string OnAnItemOfAViewsMap(bool items)
        {
            List<string> disjuncts = items
                ? ["CARDINALITY(t.\"m\") = 1", .. Enumerable.Range(1, 29).Select(i => $"t.\"m\"['k{i}'] = 'v{i}'")]
                : [.. Enumerable.Range(1, 30).Select(i => $"CARDINALITY(t.\"m\") = {i}")];

            return "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\", JSON_QUERY(c.\"DOC\", '$.x' RETURNING MAP<VARCHAR, VARCHAR>) AS \"m\" FROM products AS c) AS t "
                + $"WHERE t.\"m\"['a'] = '5' AND ({string.Join(" OR ", disjuncts)}) AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'";
        }

        /// <summary>
        /// Every half the split registers holding the service's form has a form the service evaluates once the search is
        /// done: its set holds a statement, or a logical projection over a set that does, the projection Calcite's and what it
        /// reads the service's. Planned as the harness plans for a host, with what the split rule registers recorded before
        /// Volcano takes it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A half holding a weakening that no statement takes stays a filter Calcite evaluates, which has no body for the
        /// service's form, and only the cost model keeps it out of the plan chosen. Stacked on a filter over a view on an item
        /// of its map column, the case fold's weakening was asked of the filter rule onto that filter, which never reaches the
        /// service.
        /// </para>
        /// <para>
        /// Over a traversal holding its element's filter, beside the same filter over the traversal in one set, the half was
        /// asked of the filter rule over the traversal, whose binding writes no <c>WHERE</c>; the rule binds the set through
        /// the filter it was built from, which writes one, onto which a <c>RETURNING REAL</c> comparison, which can fail, does
        /// not fold. That statement fails to implement on <c>main</c> too, for the traversal's own reason, so the plan chosen
        /// says nothing of the half.
        /// </para>
        /// <para>
        /// Over a traversal of a view computing <c>INITCAP</c>, raw and after the field trimmer, the case fold's weakening was
        /// registered over the traversal, its left side asked only whether a filter over it could reach the service, the
        /// transpose taken for granted beneath it; but the unnest rule converts a traversal only over a left side part of a
        /// statement, and nothing carries a projection out of one. The plan chosen took the correlate's transposition instead.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("map", false)]
        [InlineData("map of items", false)]
        [InlineData("traversal", false)]
        [InlineData("traversal of a view", false)]
        [InlineData("traversal of a view's array", true)]
        public void EveryHalfTheSplitRegistersHoldingTheServicesFormHasAFormTheServiceEvaluates(string shape, bool trimmed)
        {
            const string view = "(SELECT c.\"id\", c.\"DOC\", INITCAP(JSON_VALUE(c.\"DOC\", '$.region')) AS \"ic\" FROM products AS c) AS t";
            var sql = shape switch
            {
                "map" => OnAnItemOfAViewsMap(items: false),
                "map of items" => OnAnItemOfAViewsMap(items: true),
                "traversal" => "SELECT t.\"id\" FROM (SELECT c.\"id\", c.\"DOC\" FROM products AS c, UNNEST(StringToArray(JSON_QUERY(c.\"DOC\", '$.tags'))) AS u WHERE CAST(u AS VARCHAR) = 'red') AS t "
                    + "WHERE JSON_VALUE(t.\"DOC\", '$.n' RETURNING REAL) > 10 AND INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) > 'M'",
                "traversal of a view" => $"SELECT t.\"id\" FROM {view}, UNNEST(StringToArray(JSON_QUERY(t.\"DOC\", '$.tags'))) AS u WHERE INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'",
                _ => $"SELECT t.\"id\", t.\"ic\" FROM {view}, UNNEST(JSON_QUERY(t.\"DOC\", '$.tags' RETURNING VARCHAR ARRAY)) AS u(e) WHERE INITCAP(JSON_VALUE(t.\"DOC\", '$.name')) = 'Steel'",
            };

            var productions = new SplitProductions();
            var best = PlanToAsync(sql, hostRewrites: false, reduce: false, productions, trimmed);
            var planner = (VolcanoPlanner)best.getCluster().getPlanner();

            productions.Halves.Should().NotBeEmpty("the split fires: " + Plan(best));

            foreach (var half in productions.Halves.Where(half => CosmosOperators.HoldsServiceForm(half.getCondition())))
                Evaluated(planner.ensureRegistered(half, null), 0).Should().BeTrue("a half holding the service's form is one the service evaluates: {0}", half.getCondition());

            // A set holds a statement where its subset in the convention has a best; or a logical projection among its members,
            // Calcite's, reads a set that does, to three projections.
            bool Evaluated(RelNode set, int depth)
            {
                if (planner.getSubset(set, set.getTraitSet().replace(_table.Convention))?.getBest() is not null)
                    return true;

                return depth < 3 && CosmosPlanMembers.Of(set).OfType<org.apache.calcite.rel.core.Project>()
                    .Any(project => project.getConvention() == Convention.NONE && Evaluated(project.getInput(), depth + 1));
            }
        }

        /// <summary>
        /// Holds a plan chosen to what Calcite can evaluate: no filter outside the convention holds the service's form, and the
        /// plan implements after the calc pass a host runs.
        /// </summary>
        static void ImplementsWithNoServiceFormInProcess(RelNode best)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(Plan(best));

            Filters(best).Where(filter => filter is not CosmosRel).Should()
                .NotContain(filter => CosmosOperators.HoldsServiceForm(filter.getCondition()), "Calcite has no body for the service's form: " + Plan(best));

            var program = new org.apache.calcite.plan.hep.HepProgramBuilder();
            foreach (var rule in Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRules.CalcRules())
                program.addRuleInstance(rule);
            var hep = new org.apache.calcite.plan.hep.HepPlanner(program.build());
            hep.setRoot(best);
            var calcs = hep.findBestExp();

            var implement = () => new Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRelImplementor(calcs.getCluster().getRexBuilder(), new java.util.HashMap())
                .ImplementRoot((Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRel)calcs, Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorPrefer.Array);
            implement.Should().NotThrow("what Calcite evaluates holds nothing it has no body for: " + Plan(calcs));
        }

        /// <summary>
        /// Records the half of each pair the split rule registers, before Volcano takes it: the filter beneath the one left
        /// above, or the filter registered alone where nothing is left above.
        /// </summary>
        sealed class SplitProductions : RelOptListener
        {
            public List<org.apache.calcite.rel.core.Filter> Halves { get; } = new();

            public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e) { }

            public void ruleAttempted(RelOptListener.RuleAttemptedEvent e) { }

            public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e)
            {
                if (e.isBefore() && e.getRuleCall().getRule() is Adapter.Rel.Convert.CosmosFilterSplitRule && e.getRel() is org.apache.calcite.rel.core.Filter produced)
                    Halves.Add(produced.getInput() as org.apache.calcite.rel.core.Filter ?? produced);
            }

            public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

            public void relChosen(RelOptListener.RelChosenEvent e) { }
        }

        /// <summary>Counts each match the planner fires of the split rule.</summary>
        sealed class SplitMatches : RelOptListener
        {
            public int Attempted { get; private set; }

            public void relEquivalenceFound(RelOptListener.RelEquivalenceEvent e) { }

            public void ruleAttempted(RelOptListener.RuleAttemptedEvent e)
            {
                if (e.isBefore() && e.getRuleCall().getRule() is Adapter.Rel.Convert.CosmosFilterSplitRule)
                    Attempted++;
            }

            public void ruleProductionSucceeded(RelOptListener.RuleProductionEvent e) { }

            public void relDiscarded(RelOptListener.RelDiscardedEvent e) { }

            public void relChosen(RelOptListener.RelChosenEvent e) { }
        }

        /// <summary>
        /// Returns the root of the pushed-down Cosmos subtree — the highest node in the convention,
        /// which is the one that renders the whole statement.
        /// </summary>
        static RelNode FindCosmos(RelNode node)
        {
            if (node is CosmosRel)
                return node;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                if (FindCosmos((RelNode)inputs.get(i)) is RelNode found)
                    return found;

            return null!;
        }


        // ── Navigating the document ───────────────────────────────────────────────

        /// <remarks>
        /// A document path of any depth resolves, and the translator folds the whole path into one
        /// Cosmos path rather than nesting accessors.
        /// </remarks>
        [Fact]
        public void NestedPropertiesResolveToASinglePath()
        {
            var best = PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.metadata.sku') AS \"sku\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"sku\": (IS_PRIMITIVE(c.metadata.sku) ? c.metadata.sku : null) } FROM products c");
        }

        [Fact]
        public void ThreeLevelsResolveJustAsFar()
        {
            var best = PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.a.b.c') AS \"deep\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"deep\": (IS_PRIMITIVE(c.a.b.c) ? c.a.b.c : null) } FROM products c");
        }

        /// <remarks>
        /// An array index is a path segment like any other.
        /// </remarks>
        [Fact]
        public void ArrayIndexingIsPartOfThePath()
        {
            // Subscripted in the path rather than around it. A JSON path carries the index, and
            // JSON_VALUE is typed VARCHAR, so there is nothing for SQL's own subscript to apply to.
            var best = PlanToCosmos("SELECT JSON_VALUE(c.\"DOC\", '$.tags[0]') AS \"first\" FROM products AS c");

            Render(best).Should().Be("SELECT VALUE { \"first\": (IS_PRIMITIVE(c.tags[0]) ? c.tags[0] : null) } FROM products c");
        }

        /// <remarks>
        /// A non-constant key has no path form — the statement addresses a property by name, and the
        /// name is not known until the row is read — so it is declined rather than guessed at.
        /// </remarks>
        [Fact]
        public void ANonConstantKeyIsNotAPath()
        {
            var act = () => PlanToCosmos("SELECT c.\"DOC\"[c.\"id\"] AS \"dynamic\" FROM products AS c");

            act.Should().Throw<Exception>();
        }


        // ── Testing whether a property exists ─────────────────────────────────────

        /// <remarks>
        /// <para>
        /// The SQL spelling. Cosmos distinguishes an absent property from one present and null and SQL
        /// does not, so this renders as both tests — which is what makes it match a document that simply
        /// lacks the property.
        /// </para>
        /// <para>
        /// <b>And as the third test the accessor needs.</b> <c>JSON_VALUE</c> is null for an object or
        /// an array, which is exactly what <c>metadata</c> is in the documents that have it, so the two
        /// tests alone kept every one of them — measured against the emulator over document 2 of the
        /// differential seed, which Calcite does not return. This test pinned that rendering as right
        /// until it was found. <c>IS_PRIMITIVE</c> is the line <c>JSON_VALUE</c> draws, the same one
        /// its projection is guarded by.
        /// </para>
        /// </remarks>
        [Fact]
        public void IsNotNullOnADocumentPropertyTestsBothCosmosStates()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.metadata') IS NOT NULL");

            Render(best).Should().EndWith("WHERE (IS_DEFINED(c.metadata) AND NOT IS_NULL(c.metadata) AND IS_PRIMITIVE(c.metadata))");
        }

        /// <summary>
        /// <c>IS NULL</c> over an accessor is true wherever the accessor answers null.
        /// </summary>
        /// <remarks>
        /// The complement, written so that the absent case is decided by <c>IS_DEFINED</c> before any
        /// type test is asked: the record disagrees about what <c>IS_PRIMITIVE</c> says of an absent
        /// path, and <c>NOT IS_DEFINED(p) OR …</c> is true there whatever it says.
        /// </remarks>
        [Fact]
        public void IsNullOverAnAccessorIsTrueWhereTheAccessorAnswersNull()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.metadata') IS NULL"))
                .Should().Be("SELECT VALUE { \"id\": c.id } FROM products c WHERE (NOT IS_DEFINED(c.metadata) OR IS_NULL(c.metadata) OR NOT IS_PRIMITIVE(c.metadata))");
        }

        /// <summary>
        /// The null test reads each accessor's own null set: the type a <c>RETURNING</c> names, and
        /// the fragment <c>JSON_QUERY</c> answers.
        /// </summary>
        /// <remarks>
        /// <c>JSON_QUERY</c> is the mirror of <c>JSON_VALUE</c>, null for every scalar, so <c>IS NULL</c>
        /// over it was false of a stored string Calcite answers null for. A typed <c>RETURNING</c> is
        /// null wherever the value is not of its type — an object, which Calcite answers null for, and
        /// another scalar, which the standard answers null for and Calcite raises over. The raw value
        /// is null only where it is absent or null, and keeps the two tests it always had. Since the switch (h15)
        /// <c>JSON_QUERY</c>'s is written as the structure tests' negation alone, true over an absent path and a null as
        /// the type tests never answer undefined: a respelling.
        /// </remarks>
        [Fact]
        public void TheNullTestReadsEachAccessorsOwnNullSet()
        {
            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_QUERY(c.\"DOC\", '$.metadata') IS NULL"))
                .Should().EndWith("WHERE (NOT (IS_ARRAY(c.metadata) OR IS_OBJECT(c.metadata)))");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE JSON_VALUE(c.\"DOC\", '$.metadata' RETURNING INTEGER) IS NOT NULL"))
                .Should().EndWith("WHERE (IS_DEFINED(c.metadata) AND NOT IS_NULL(c.metadata) AND IS_NUMBER(c.metadata))");

            Render(PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE c.\"$.category\" IS NULL"))
                .Should().EndWith("WHERE (NOT IS_DEFINED(c.category) OR IS_NULL(c.category))");
        }

        /// <summary>
        /// A view's column bound to the accessor is held to the accessor's null set.
        /// </summary>
        /// <remarks>
        /// The reading the binding carries is what says the column is the accessor's text rather than
        /// the value — the same thing that holds a comparison over it to the accessor's tests (#83).
        /// </remarks>
        [Fact]
        public void IsNotNullOverAViewColumnReadsTheAccessorsNullSet()
        {
            Render(PlanToCosmos("SELECT p.\"id\" FROM (SELECT c.\"id\", JSON_VALUE(c.\"DOC\", '$.label') AS \"Label\" FROM products AS c) AS p WHERE p.\"Label\" IS NOT NULL"))
                .Should().EndWith("WHERE (IS_DEFINED(c.label) AND NOT IS_NULL(c.label) AND IS_PRIMITIVE(c.label))");
        }

        /// <remarks>
        /// The exact spelling, for a query that needs to tell absent from null — which SQL cannot say and
        /// this adapter's own operator can. It reaches the validator through the chained operator table.
        /// </remarks>
        [Fact]
        public void IsDefinedTestsExistenceAlone()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE IS_DEFINED(JSON_VALUE(c.\"DOC\", '$.metadata'))");

            Render(best).Should().Contain("WHERE IS_DEFINED(c.metadata)");
        }

        /// <remarks>
        /// Existence of a nested property, which is the same question one level down and the same path.
        /// </remarks>
        [Fact]
        public void IsDefinedReachesANestedProperty()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE IS_DEFINED(JSON_VALUE(c.\"DOC\", '$.metadata.sku'))");

            Render(best).Should().Contain("WHERE IS_DEFINED(c.metadata.sku)");
        }


        // ── Ranking by a scoring function ─────────────────────────────────────────

        /// <remarks>
        /// Calcite expresses this as three nodes — project the score, sort on it, project it away — and
        /// the first is a statement Cosmos rejects, a scoring function not being projectable. The whole
        /// shape collapses into one clause, and the score never appears in the select list.
        /// </remarks>
        [Fact]
        public void OrderingByAScoreBecomesOrderByRank()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c ORDER BY FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");
            var sql = Render(best);

            sql.Should().Be("SELECT TOP 10 VALUE { \"id\": c.id } FROM products c ORDER BY RANK FULLTEXTSCORE(c.name, @p0)");
            sql.Should().NotContain("\"$f");
        }

        /// <remarks>
        /// The keyword binds like any other literal, so the statement text does not vary with it.
        /// </remarks>
        [Fact]
        public void TheRankKeywordIsBound()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\" FROM products AS c ORDER BY FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 5 ROWS ONLY"));

            query.Parameters.Should().ContainSingle().Which.Value.Should().Be("steel");
        }

        /// <remarks>
        /// RRF fuses two scores, and its arguments are themselves scoring functions rather than paths.
        /// </remarks>
        [Fact]
        public void RrfFusesTwoScores()
        {
            var best = PlanToCosmos(
                "SELECT c.\"id\" FROM products AS c " +
                "ORDER BY RRF(FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel'), FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.tags'), 'frame')) DESC " +
                "FETCH FIRST 10 ROWS ONLY");

            Render(best).Should().Contain("ORDER BY RANK RRF(FULLTEXTSCORE(c.name, @p0), FULLTEXTSCORE(c.tags, @p1))");
        }

        /// <remarks>
        /// A scoring function anywhere but the rank clause is refused: the service will not project one,
        /// and will not filter on one either.
        /// </remarks>
        [Fact]
        public void AProjectedScoreIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') AS \"s\" FROM products AS c");

            act.Should().Throw<Exception>();
        }

        [Fact]
        public void AScoreInAPredicateIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') > 1");

            act.Should().Throw<Exception>();
        }


        /// <remarks>
        /// The shape the cast case exists for, reached from SQL rather than built by hand: comparing
        /// against a function that returns a double coerces the literal, so the predicate arrives with a
        /// cast wrapped around the bound. Declining it would decline the predicate.
        /// </remarks>
        [Fact]
        public void AComparisonAgainstAVectorDistancePushes()
        {
            var best = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE VECTORDISTANCE(JSON_VALUE(c.\"DOC\", '$.a'), JSON_VALUE(c.\"DOC\", '$.b')) < 0.5");

            Render(best).Should().Contain("WHERE (VECTORDISTANCE(c.a, c.b) < @p0)");
        }


        // ── The declaration prices a full text call, and gates a vector one ──────────
        //
        // A full text predicate over a path the container declares nothing about was refused, on a
        // measurement of a bodyless 400 that no longer reproduces: measured against three accounts
        // and four containers, the service answers the predicates and the score over an undeclared
        // path, over a container with no policy, and on an account without the capability (#85). So
        // the declaration decides the price -- an index seek over /name, a scan over /description --
        // and the plan pushes either way. Refusing it had the worse failure: the declined call was
        // left in process, where it has no body.

        /// <summary>
        /// The predicate pushes over an undeclared path, and costs more than over a declared one.
        /// </summary>
        [Fact]
        public void AFullTextPredicateOverAnUndeclaredPathIsPushedDownAndPricedAsAScan()
        {
            var undeclared = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE FULLTEXTCONTAINS(JSON_VALUE(c.\"DOC\", '$.description'), 'steel')");
            var declared = PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE FULLTEXTCONTAINS(JSON_VALUE(c.\"DOC\", '$.name'), 'steel')");

            Render(undeclared).Should().Contain("WHERE FULLTEXTCONTAINS(c.description, @p0)");

            SelfCost(Find<CosmosFilter>(declared)).isLt(SelfCost(Find<CosmosFilter>(undeclared)))
                .Should().BeTrue("a scan costs more than an index seek");
        }

        /// <summary>
        /// And the score, which reaches the rank clause through a different rule and is priced by
        /// the node it becomes.
        /// </summary>
        [Fact]
        public void ARankOverAnUndeclaredPathIsPushedDownAndPricedAsAScan()
        {
            var undeclared = PlanToCosmos("SELECT c.\"id\" FROM products AS c ORDER BY FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.description'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");
            var declared = PlanToCosmos("SELECT c.\"id\" FROM products AS c ORDER BY FULLTEXTSCORE(JSON_VALUE(c.\"DOC\", '$.name'), 'steel') DESC FETCH FIRST 10 ROWS ONLY");

            Render(undeclared).Should().Contain("ORDER BY RANK FULLTEXTSCORE(c.description, @p0)");

            SelfCost(Find<CosmosRank>(declared)).isLt(SelfCost(Find<CosmosRank>(undeclared)))
                .Should().BeTrue("a scan costs more than an index seek");
        }

        /// <summary>
        /// What a node says it costs on its own, which is where the declaration is priced.
        /// </summary>
        static RelOptCost SelfCost(RelNode node)
        {
            return node.computeSelfCost(node.getCluster().getPlanner(), node.getCluster().getMetadataQuery())!;
        }

        static T Find<T>(RelNode node) where T : RelNode
        {
            if (node is T found)
                return found;

            var inputs = node.getInputs();
            for (var i = 0; i < inputs.size(); i++)
                if (Find<T>((RelNode)inputs.get(i)) is T inner)
                    return inner;

            throw new XunitException($"No {typeof(T).Name} in the plan: " + Plan(node));
        }

        /// <remarks>
        /// A vector distance needs one of its two vectors to be a declared path. <c>/a</c> is one and
        /// <c>/b</c> is not, so the test above pushes on the strength of the first argument alone;
        /// with neither declared there is nothing for the service to search.
        /// </remarks>
        [Fact]
        public void AVectorDistanceOverUndeclaredPathsIsNotPushedDown()
        {
            var act = () => PlanToCosmos("SELECT c.\"id\" FROM products AS c WHERE VECTORDISTANCE(JSON_VALUE(c.\"DOC\", '$.b'), JSON_VALUE(c.\"DOC\", '$.d')) < 0.5");

            act.Should().Throw<Exception>();
        }

        // ── Point lookup ──────────────────────────────────────────────────────────

        /// <remarks>
        /// A lookup by id and a complete partition key is a read, not a query: about 1 RU against the
        /// 2.3 a query costs at best, and no query engine.
        /// </remarks>
        [Fact]
        public void IdAndPartitionKeyBecomeAPointRead()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x' AND c.\"$.category\" = 'bikes'"));

            query.PointReadId.Should().Be("x");
            query.PartitionKeyValues.Should().Equal("bikes");
        }

        /// <remarks>
        /// <b>The predicate must say nothing else.</b> A point read applies no predicate of its own, so
        /// under an extra conjunct it would return a document the query excludes — a wrong answer rather
        /// than a slow one. The statement is still rendered and still executed; it is just executed as a
        /// query.
        /// </remarks>
        [Fact]
        public void AResidualPredicateRulesOutAPointRead()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x' AND c.\"$.category\" = 'bikes' AND c.\"_ts\" > 100"));

            query.PointReadId.Should().BeNull();
            query.PartitionKeyValues.Should().Equal("bikes");
        }

        [Fact]
        public void AnIdWithoutThePartitionKeyIsNotAPointRead()
        {
            Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x'")).PointReadId.Should().BeNull();
        }

        [Fact]
        public void APartitionKeyWithoutAnIdIsNotAPointRead()
        {
            Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"$.category\" = 'bikes'")).PointReadId.Should().BeNull();
        }

        /// <remarks>
        /// A read returns one document whole. A row limit and an ordering describe a result set rather
        /// than a document, so either rules it out even though the predicate would allow it.
        /// </remarks>
        [Fact]
        public void ARowLimitRulesOutAPointRead()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE c.\"id\" = 'x' AND c.\"$.category\" = 'bikes' FETCH FIRST 1 ROWS ONLY"));

            query.PointReadId.Should().BeNull();
        }

        /// <remarks>
        /// Under a disjunction an equality does not constrain the whole predicate, so it pins nothing —
        /// the same reason the partition key is not recovered from one.
        /// </remarks>
        [Fact]
        public void ADisjunctionIsNotAPointRead()
        {
            var query = Query(PlanToCosmos("SELECT * FROM products AS c WHERE (c.\"id\" = 'x' AND c.\"$.category\" = 'bikes') OR c.\"id\" = 'y'"));

            query.PointReadId.Should().BeNull();
        }

        /// <remarks>
        /// A projection of plain paths still reads: the converter walks each path in the returned
        /// document rather than naming a property of an object the statement never constructed.
        /// </remarks>
        [Fact]
        public void AProjectionOfPathsStillPointReads()
        {
            var query = Query(PlanToCosmos("SELECT c.\"id\", c.\"$.category\" FROM products AS c WHERE c.\"id\" = 'x' AND c.\"$.category\" = 'bikes'"));

            query.PointReadId.Should().Be("x");
        }


        // ── Hierarchical partition keys ───────────────────────────────────────────

        static readonly CosmosContainerMetadata Tenanted = TestReasoning.Bind(new CosmosContainerMetadata("products", new[] { "/tenant", "/user" }));

        /// <summary>
        /// Plans against a container whose partition key is hierarchical.
        /// </summary>
        CosmosQuery TenantedQuery(string sql)
        {
            _table = new CosmosTable(Tenanted);

            var logical = PlanLogical(sql);
            var planner = (VolcanoPlanner)logical.getCluster().getPlanner();

            foreach (var rule in CosmosRules.GetRules(_table.Convention))
                planner.addRule(rule);

            planner.setRoot(planner.changeTraits(logical, logical.getTraitSet().replace(_table.Convention).simplify()));
            var best = planner.findBestExp();

            var implementor = new CosmosImplementor(best.getCluster().getRexBuilder(), Tenanted);
            implementor.Visit(best);
            return implementor.Build();
        }

        /// <remarks>
        /// Cosmos routes on any prefix of a hierarchical key, so pinning the outermost path reaches the
        /// partitions under that tenant rather than every partition in the container. Recovering only a
        /// complete key threw that away.
        /// </remarks>
        [Fact]
        public void APinnedOutermostPathRoutesOnThePrefix()
        {
            var query = TenantedQuery("SELECT * FROM products AS c WHERE c.\"$.tenant\" = 'acme'");

            query.PartitionKeyValues.Should().Equal("acme");
            query.PartitionKeyIsComplete.Should().BeFalse();
        }

        [Fact]
        public void PinningEveryPathIsACompleteKey()
        {
            var query = TenantedQuery("SELECT * FROM products AS c WHERE c.\"$.tenant\" = 'acme' AND c.\"$.user\" = 'kim'");

            query.PartitionKeyValues.Should().Equal("acme", "kim");
            query.PartitionKeyIsComplete.Should().BeTrue();
        }

        /// <remarks>
        /// Prefix means prefix. Routing is on the leading components, so pinning an inner path without
        /// the one above it narrows nothing and must not be presented as though it did.
        /// </remarks>
        [Fact]
        public void AnInnerPathWithoutTheOuterRoutesNothing()
        {
            var query = TenantedQuery("SELECT * FROM products AS c WHERE c.\"$.user\" = 'kim'");

            query.PartitionKeyValues.Should().BeNull();
        }

        /// <remarks>
        /// A prefix routes to a set of partitions and does not identify a document, so it cannot carry
        /// a point read however much of the predicate is an id.
        /// </remarks>
        [Fact]
        public void APrefixCannotCarryAPointRead()
        {
            var query = TenantedQuery("SELECT * FROM products AS c WHERE c.\"$.tenant\" = 'acme' AND c.\"id\" = 'x'");

            query.PartitionKeyValues.Should().Equal("acme");
            query.PointReadId.Should().BeNull();
        }


        // ── What the table claims about ordering ──────────────────────────────────

        /// <remarks>
        /// A probe, not a specification. RelOptTableImpl.getCollationList returns the statistic's
        /// collations, and RelMdCollation reports them as the collation <em>of a scan</em> — that is,
        /// the order rows already arrive in. Whether the planner is being told that is what this asks.
        /// </remarks>
        [Fact]
        public void AScanIsNotClaimedToBeSorted()
        {
            var best = PlanToCosmos("SELECT * FROM products");
            var mq = best.getCluster().getMetadataQuery();

            var collations = mq.collations(best);

            // The container declares a composite index over (/id, /_ts). An index permits an ORDER BY;
            // it does not order a query that has none, and Cosmos guarantees no order without one. A
            // scan claiming a collation would licence the planner to drop a Sort that asked for it.
            collations.Should().NotBeNull();
            collations.size().Should().Be(0, "a Cosmos scan returns rows in no guaranteed order");
        }

    }

}