using System.Collections.Generic;
using System.Linq;

using Apache.Calcite.Cosmos.Adapter.Client;
using Apache.Calcite.Cosmos.Adapter.Metadata;
using Apache.Calcite.Cosmos.Adapter.Rel;
using Apache.Calcite.Cosmos.Adapter.Rel.Convert;
using Apache.Calcite.Cosmos.Adapter.Sql;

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


namespace Apache.Calcite.Cosmos.Adapter.Tests.EndToEnd
{

    /// <summary>
    /// What a prepared statement's <c>?</c> does to a plan: the value belongs to the execution, and
    /// everything decided here is decided from the type.
    /// </summary>
    /// <remarks>
    /// A host that prepares once and runs many times parameterises its values — Entity Framework does
    /// it for every filter and for every <c>Take</c>, a literal one included — so this is the ordinary
    /// shape rather than an exotic one. A limit asked for its count and threw; a comparison was
    /// weakened to a definedness test and rechecked in process. Both were asking for a value the plan
    /// was never going to have.
    /// </remarks>
    public class CosmosParameterPlanningTests
    {

        static readonly CosmosContainerMetadata Items = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" }));

        static RelNode PlanToCosmos(string sql) => PlanToCosmos(sql, null);

        static RelNode PlanToCosmos(string sql, org.apache.calcite.plan.Context? context, CosmosContainerMetadata? container = null, bool library = false)
        {
            var typeFactory = new JavaTypeFactoryImpl();
            var table = new CosmosTable(container ?? Items);

            var rootSchema = CalciteSchema.createRootSchema(false);
            rootSchema.add("items", table);

            var properties = new java.util.Properties();
            properties.setProperty("caseSensitive", "true");

            var catalogReader = new CalciteCatalogReader(rootSchema, java.util.Collections.emptyList(), typeFactory, new CalciteConnectionConfigImpl(properties));
            var parsed = SqlParser.create(sql, SqlParser.config().withUnquotedCasing(Casing.UNCHANGED)).parseQuery();

            var operators = org.apache.calcite.sql.util.SqlOperatorTables.chain(
                SqlStdOperatorTable.instance(), Adapter.Sql.CosmosOperators.Instance);
            if (library)
                operators = org.apache.calcite.sql.util.SqlOperatorTables.chain(operators,
                    SqlLibraryOperatorTableFactory.INSTANCE.getOperatorTable(java.util.EnumSet.of(SqlLibrary.MYSQL, SqlLibrary.BIG_QUERY)));

            var validator = SqlValidatorUtil.newValidator(operators, catalogReader, typeFactory, SqlValidator.Config.DEFAULT);

            var planner = context is null ? new VolcanoPlanner() : new VolcanoPlanner(context);
            planner.addRelTraitDef(ConventionTraitDef.INSTANCE);

            var cluster = RelOptCluster.create(planner, new RexBuilder(typeFactory));
            var converter = new SqlToRelConverter(null, validator, catalogReader, cluster, StandardConvertletTable.INSTANCE, SqlToRelConverter.config());
            var logical = converter.convertQuery(validator.validate(parsed), false, true).project();

            foreach (var rule in CosmosRules.GetRules(table.Convention))
                planner.addRule(rule);

            foreach (var rule in Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorRules.Rules())
                planner.addRule(rule);

            var desired = logical.getTraitSet().replace(Apache.Calcite.Extensions.Adapter.Cursor.ClrCursorConvention.Instance).simplify();
            planner.setRoot(planner.changeTraits(logical, desired));

            return planner.findBestExp();
        }

        /// <summary>
        /// The deepest node still in the Cosmos convention, which is the statement's root.
        /// </summary>
        /// <param name="node">The node to search from.</param>
        /// <returns>The node, or <c>null</c> where the plan reached the service at all.</returns>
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

        /// <summary>
        /// Renders the statement a plan's Cosmos subtree carries.
        /// </summary>
        /// <param name="sql">The SQL to plan.</param>
        /// <returns>The statement.</returns>
        static CosmosQuery Query(string sql, org.apache.calcite.plan.Context? context = null)
        {
            var best = PlanToCosmos(sql, context);
            var implementor = new CosmosImplementor(best.getCluster().getRexBuilder(), Items);
            implementor.Visit(FindCosmos(best));
            return implementor.Build();
        }

        static string PlanText(string sql) => RelOptUtil.toString(PlanToCosmos(sql)).Trim().Replace("\r\n", "\n");

        /// <summary>
        /// A parameterised row limit reaches the service instead of throwing. #103.
        /// </summary>
        /// <remarks>
        /// The count was read with <c>RexLiteral.intValue</c>, which asserts its argument is a literal
        /// — so a plan that carried a parameter there planned happily and threw only when it ran, and
        /// <c>Take</c> and <c>First</c> over a Cosmos-backed entity failed outright.
        /// </remarks>
        [Fact]
        public void AParameterisedRowLimitReachesTheService()
        {
            var query = Query("""SELECT c."id" FROM items AS c FETCH NEXT ? ROWS ONLY""");

            query.Sql.Should().Contain("LIMIT @", "the name is written where the digits would have gone: " + query.Sql);
            query.Parameters.Should().ContainSingle(p => p.Value is CosmosDynamicValue,
                "and the slot behind it is left for the execution");
            query.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Single().RowCount.Should().Be("FETCH", "the slot holds a count, which the limit reads");
        }

        /// <summary>
        /// A row count, literal or parameter, is the rows Calcite's limit takes for it: a fraction its ceiling, a count past
        /// an int the most the statement writes, under the rounding policy the planner's context holds, which a
        /// parameter's slot carries to the bind.
        /// </summary>
        /// <remarks>
        /// <c>RexLiteral.intValue</c> cut a literal to its whole part, so <c>FETCH FIRST 2.5 ROWS ONLY</c> sent
        /// <c>LIMIT 2</c> where Calcite takes three rows, and failed planning past an int, where Calcite takes every row
        /// (<c>Calcite.ARowCountIsTakenToItsCeiling</c>).
        /// </remarks>
        [Fact]
        public void ARowCountIsTheRowsCalcitesLimitTakes()
        {
            Query("""SELECT c."id" FROM items AS c FETCH FIRST 2.5 ROWS ONLY""").Sql.Should().EndWith("OFFSET 0 LIMIT 3");
            Query("""SELECT c."id" FROM items AS c FETCH FIRST 3000000000 ROWS ONLY""").Sql.Should().EndWith("OFFSET 0 LIMIT 2147483647");
            Query("""SELECT c."id" FROM items AS c ORDER BY c."_ts" OFFSET 2.5 ROWS FETCH NEXT 2 ROWS ONLY""").Sql.Should().EndWith("OFFSET 3 LIMIT 2");

            var floor = org.apache.calcite.plan.Contexts.of(new Floor());
            Query("""SELECT c."id" FROM items AS c FETCH FIRST 2.5 ROWS ONLY""", floor).Sql.Should().EndWith("OFFSET 0 LIMIT 2", "the planner's rounding policy comes first");
            Query("""SELECT c."id" FROM items AS c FETCH FIRST ? ROWS ONLY""", floor).Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Single().RowCountRounding
                .Should().BeOfType<Floor>("and a parameter's slot carries it to the bind");
        }

        /// <summary>A rounding policy that takes a count down to its whole part.</summary>
        sealed class Floor : org.apache.calcite.adapter.enumerable.FetchOffsetRoundingPolicy
        {

            public java.math.BigDecimal round(java.math.BigDecimal value) => value.setScale(0, java.math.RoundingMode.FLOOR);

        }

        /// <summary>
        /// Both halves of the clause, and the one <c>ORDER BY RANK</c> writes, are the same question.
        /// </summary>
        [Fact]
        public void AParameterisedOffsetAndLimitBothReachTheService()
        {
            var query = Query("""SELECT c."id" FROM items AS c ORDER BY c."_ts" OFFSET ? ROWS FETCH NEXT ? ROWS ONLY""");

            query.Sql.Should().Contain("OFFSET @").And.Contain("LIMIT @");
            query.Parameters.Should().HaveCount(2).And.OnlyContain(p => p.Value is CosmosDynamicValue);
        }

        /// <summary>
        /// A page whose size the plan does not know asks for the service's own page rather than for a
        /// page it cannot size.
        /// </summary>
        /// <remarks>
        /// Not a loss: <c>MaxItemCount</c> is a hint about how many rows come back per round trip, and
        /// what bounds the result is the <c>LIMIT</c> the statement already carries.
        /// </remarks>
        [Fact]
        public void AnUnknownLimitLeavesThePageSizeToTheService()
        {
            Query("""SELECT c."id" FROM items AS c FETCH NEXT ? ROWS ONLY""").MaxItemCount
                .Should().BeNull();

            Query("""SELECT c."id" FROM items AS c FETCH NEXT 3 ROWS ONLY""").MaxItemCount
                .Should().Be(3, "while a count the plan does have still sizes the page");
        }

        /// <summary>
        /// A parameterised comparison over a path the service types is pushed exactly.
        /// </summary>
        /// <remarks>
        /// <c>id</c> is a string on every container by the service's own guarantee, so there is no
        /// second type for the comparison to disagree over and nothing to weaken. Whoever supplies the
        /// value does not enter into it.
        /// </remarks>
        [Fact]
        public void AParameterisedComparisonOverATypedPathIsPushedExactly()
        {
            const string Sql = """SELECT c."id" FROM items AS c WHERE c."id" = ?""";

            Query(Sql).Sql.Should().Contain("c.id = @");

            PlanText(Sql).Should().NotContain("ClrCursorFilter",
                "so nothing is left above to recheck it: " + PlanText(Sql));
        }

        /// <summary>
        /// Over an undeclared document path it is weakened instead, and that is the value's absence
        /// rather than the parameter's.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The accessor renders every JSON scalar as text, so an equality against text is exact only
        /// where the text is one no number and no boolean renders as — which is a fact about the
        /// <em>value</em>, and a parameter has none to inspect. So the conjunct pushes weakened and
        /// the equality is rechecked above, which is the same trade the adapter makes for any
        /// comparison it cannot show exact.
        /// </para>
        /// <para>
        /// This is what degrades when a plan is given less to work with, and it is sound rather than
        /// unfortunate: the rows are right either way.
        /// </para>
        /// <para>
        /// The weakening is the rendering graph's, of the comparison with the parameter's place, which holds every string
        /// the value may be. An inequality sends its string branch: the property a value of another kind, which Calcite
        /// renders, or a string unequal to the value, beside the value's null test, which SQL's null needs where the service
        /// keeps a string unequal to null. An equality, an ordering over strings whose orders may part and a <c>LIKE</c>
        /// send the property's presence alone.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("=", "IS_DEFINED(c.type)")]
        [InlineData("<>", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (NOT IS_NULL(@p1) AND (c.type != @p0))))")]
        [InlineData(">", "IS_DEFINED(c.type)")]
        [InlineData("<=", "IS_DEFINED(c.type)")]
        [InlineData("LIKE", "IS_DEFINED(c.type)")]
        public void OverAnUndeclaredPathTheComparisonIsWeakenedRatherThanRefused(string op, string weakening)
        {
            var sql = $"""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') {op} ?""";

            Query(sql).Sql.Should().EndWith("WHERE " + weakening,
                "the restriction the comparison implies still reaches the service, and only that");

            PlanText(sql).Should().Contain("ClrCursorFilter",
                "and the comparison itself is rechecked above: " + PlanText(sql));
        }

        /// <summary>
        /// Over a property that may hold a number or a boolean but whose declared strings stay below U+D800, an
        /// <c>enum</c> here, an ordering with a parameter sends its string branch on Azure, as the inequality does: there the
        /// service's code point order is Calcite's UTF-16 order against every value. Under the emulator's set, whose stored
        /// order moves U+0000, which the value bound may hold whatever the property holds, an ordering sends the property's
        /// presence, and the inequality its branch.
        /// </summary>
        /// <remarks>
        /// The branch names the value's slot, so it carries a fallback entry with its recheck, which a lone surrogate, which
        /// no target can be sent, sends as <c>true</c>
        /// (<c>RenderingSoundnessTests.AnOrderingsStringBranchAgainstAParameterAnswersAsCalciteDoes</c>).
        /// </remarks>
        [Theory]
        [InlineData("<", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (c.type < @p0)))", "IS_DEFINED(c.type)")]
        [InlineData("<=", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (c.type <= @p0)))", "IS_DEFINED(c.type)")]
        [InlineData(">", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (c.type > @p0)))", "IS_DEFINED(c.type)")]
        [InlineData(">=", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (c.type >= @p0)))", "IS_DEFINED(c.type)")]
        [InlineData("<>", "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (NOT IS_NULL(@p1) AND (c.type != @p0))))",
            "(IS_DEFINED(c.type) AND (NOT IS_STRING(c.type) OR (NOT IS_NULL(@p1) AND (c.type != @p0))))")]
        public void OverAPropertyWhoseDeclaredStringsStayBelowD800AnOrderingSendsItsStringBranchOnAzure(string op, string azure, string emulator)
        {
            var sql = $"""SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.type') {op} ?""";
            foreach (var (target, weakening) in new[] { (CosmosServiceTarget.Azure, azure), (CosmosServiceTarget.Emulator, emulator) })
            {
                var enumerated = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" }))
                    .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "properties": { "type": { "enum": ["open", "closed", 0, 1, true] } } }""")))
                    .WithServiceTarget(target);
                var best = PlanToCosmos(sql, null, enumerated);
                RelOptUtil.toString(best).Should().Contain("ClrCursorFilter", $"the comparison itself is rechecked above under {target}");

                var query = CosmosConverters.GenerateQuery(FindCosmos(best), best.getCluster().getRexBuilder()).Query;
                query.Sql.Should().EndWith("WHERE " + weakening, $"what the comparison implies is sent under {target}");
                if (weakening.Contains("@p0", System.StringComparison.Ordinal))
                    query.Fallbacks.Should().ContainSingle(f => f.Slots.SequenceEqual(new[] { "@p0" }) && f.Recheck != null,
                        $"the branch names the value's slot, which a value no target can be sent sends as true, under {target}");
                else
                    query.Fallbacks.Should().BeNullOrEmpty($"presence names no slot under {target}");
            }
        }

        /// <summary>
        /// <c>REVERSE</c> of a property the schema declares a string, compared with a parameter, is computed in process on
        /// Azure wherever the value sent may hold a supplementary character, in every position
        /// (<c>Service.ReverseComparedWithASupplementaryValueKeepsNothing</c>): its <c>WHERE</c> keeps nothing under
        /// <c>=</c> though Calcite keeps the document reversed to the value; its <c>!=</c> drops that document as Calcite's
        /// <c>&lt;&gt;</c> does, which cannot tell false from undefined, so a <c>NOT</c> of it is not vouched for; and no
        /// ordering was asked there. An ordering beneath a <c>NOT</c> is never anchored, so it stays in process whatever
        /// characters the schema keeps the property to.
        /// </summary>
        [Theory]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) = ?""", false)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) IN (?, 'zz')""", false)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) = ? OR JSON_VALUE(c."DOC", '$.k') = ?""", false)]
        [InlineData("""NOT (REVERSE(JSON_VALUE(c."DOC", '$.s')) = ?)""", false)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ?""", false)]
        [InlineData("""NOT (REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ?)""", false)]
        [InlineData("""(REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ?) IS FALSE""", false)]
        [InlineData("""(REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ?) IS NOT TRUE""", false)]
        [InlineData("""CASE WHEN REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ? THEN FALSE ELSE TRUE END""", false)]
        [InlineData("""NOT (REVERSE(JSON_VALUE(c."DOC", '$.s')) <> ? AND JSON_VALUE(c."DOC", '$.k') = ?)""", false)]
        [InlineData("""NOT (REVERSE(JSON_VALUE(c."DOC", '$.s')) < ?)""", false)]
        [InlineData("""NOT (REVERSE(JSON_VALUE(c."DOC", '$.s')) < ?)""", true)]
        public void AReverseComparedWithAParameterIsComputedInProcessOnAzure(string predicate, bool lowered)
        {
            var schema = lowered
                ? """{ "type": "object", "properties": { "s": { "type": "string", "pattern": "^[a-z]*$" }, "k": { "type": "string" } }, "required": ["s"] }"""
                : """{ "type": "object", "properties": { "s": { "type": "string" }, "k": { "type": "string" } }, "required": ["s"] }""";
            var declared = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(schema)))
                .WithServiceTarget(CosmosServiceTarget.Azure);
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {predicate}""", null, declared, library: true);
            var query = CosmosConverters.GenerateQuery(FindCosmos(best), best.getCluster().getRexBuilder()).Query;
            query.Sql.Should().NotContain("REVERSE(c.s)", "Azure's WHERE answers REVERSE compared with a value holding a supplementary character as nothing vouches for: " + query.Sql);
            RelOptUtil.toString(best).Should().Contain("ClrCursorFilter", "the comparison is Calcite's");
        }

        /// <summary>
        /// An ordering of <c>REVERSE</c> against a parameter, standing beneath <c>AND</c> and <c>OR</c> alone, is sent on
        /// Azure anchored, whatever characters the schema keeps the property to: a value holding a supplementary character is
        /// never sent, its bound standing in its place and the rows checked in process, so Azure is sent only values below
        /// U+D800, which it answers as their projection.
        /// </summary>
        [Theory]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) < ?""", false)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) < ?""", true)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) >= ?""", true)]
        [InlineData("""REVERSE(JSON_VALUE(c."DOC", '$.s')) BETWEEN ? AND ?""", true)]
        public void AReverseOrderedAgainstAParameterIsSentAnchoredOnAzure(string predicate, bool lowered)
        {
            var schema = lowered
                ? """{ "type": "object", "properties": { "s": { "type": "string", "pattern": "^[a-z]*$" } }, "required": ["s"] }"""
                : """{ "type": "object", "properties": { "s": { "type": "string" } }, "required": ["s"] }""";
            var declared = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse(schema)))
                .WithServiceTarget(CosmosServiceTarget.Azure);
            var best = PlanToCosmos($"""SELECT c."id" FROM items AS c WHERE {predicate}""", null, declared, library: true);
            var query = CosmosConverters.GenerateQuery(FindCosmos(best), best.getCluster().getRexBuilder()).Query;
            query.Sql.Should().Contain("(REVERSE(c.s) ", "the ordering is sent");
            query.Order.Should().NotBeNull("the ordering is anchored");
            query.Order!.Comparisons.Should().NotBeEmpty().And.OnlyContain(c => c.Outside.HasFlag(Apache.Calcite.Cosmos.Facts.JsonCharacterBand.Surrogates),
                "a value holding a supplementary character is replaced by its bound");
        }

        /// <summary>
        /// The plan reasons from the type and never from the value.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A column computed from parameters alone reads nothing of the document, and is computed above the statement
        /// rather than echoed through it: the service would hand back what it was sent, and a parameter holding a lone
        /// surrogate when the statement runs fails at the SDK's encoder, where Calcite answers. Measured, a function over a
        /// parameter that stays in process — <c>UPPER(CAST(? AS VARCHAR))</c> — sent <c>"$f1": @p0</c> for it to compute.
        /// A comparison that reads the document sends its parameter, which the service has to read.
        /// </para>
        /// </remarks>
        [Theory]
        [InlineData("""UPPER(CAST(? AS VARCHAR))""")]
        [InlineData("""TRIM(CAST(? AS VARCHAR))""")]
        [InlineData("""CAST(? AS VARCHAR)""")]
        public void AColumnComputedFromParametersAloneIsNeverSent(string expression)
        {
            var query = Query($"""SELECT {expression} AS "v", c."id" FROM items AS c""");

            query.Sql.Should().NotContain("@p", "the column is computed above the statement: " + query.Sql);
            query.Parameters.Should().BeEmpty();

            Query("""SELECT c."id" FROM items AS c WHERE c."id" = ?""").Parameters.Should().Contain(p => p.Value is CosmosDynamicValue, "a parameter the service reads is sent");
        }

        /// <summary>
        /// A parameter of an interval type is never sent, as no literal of one is: the service holds no interval. A
        /// null test of one is computed in process, and a conjunct beside it is still sent.
        /// </summary>
        /// <remarks>
        /// Calcite's planning leaves <c>CAST(? AS INTERVAL DAY) IS NULL</c> as a null test of the parameter itself,
        /// which was sent as <c>IS_NULL(@p0)</c> over the count Calcite holds the interval in, answered from the value
        /// bound, where Calcite's plan answers otherwise (<see cref="CosmosConnectionPlanningTests"/>).
        /// </remarks>
        [Theory]
        [InlineData("""CAST(? AS INTERVAL DAY TO SECOND) IS NULL OR c."id" = 'a'""", false)]
        [InlineData("""CAST(? AS INTERVAL DAY) IS NULL AND c."id" = 'a'""", true)]
        [InlineData("""CAST(? AS INTERVAL DAY) IS NOT NULL AND c."id" = 'a'""", true)]
        [InlineData("""CAST(? AS INTERVAL YEAR) IS NULL AND c."id" = 'a'""", true)]
        [InlineData("""CAST(? AS INTERVAL YEAR TO MONTH) IS NULL AND c."id" = 'a'""", true)]
        public void AnIntervalParameterIsNeverSent(string predicate, bool besideSent)
        {
            var query = Query($"""SELECT c."id" FROM items AS c WHERE {predicate}""");

            query.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Should().BeEmpty("no slot holds the interval: " + query.Sql);
            if (besideSent)
                query.Sql.Should().Contain("c.id = @p", "the conjunct beside it is sent");
        }

        /// <summary>
        /// A parameter of a <c>UUID</c>, a <c>BINARY</c> or a <c>VARBINARY</c> type is never sent, as no literal of one is:
        /// Calcite holds its value as a Java object, which no value the service holds is. A comparison with one is computed
        /// in process, and a conjunct beside it is still sent.
        /// </summary>
        /// <remarks>
        /// A <c>RETURNING UUID</c> or a binary <c>RETURNING</c> compared with a parameter was sent as <c>c.u = @p0</c>, bound
        /// to the <c>UuidValue</c> or the <c>ByteString</c> Calcite converts the value to, which the SDK writes as an object,
        /// so the statement answered where Calcite's plan fails (<see cref="CosmosConnectionPlanningTests"/>). A path declared
        /// to spell a UUID is compared in that spelling, through a slot of its own (Chapter 14).
        /// </remarks>
        [Theory]
        [InlineData("""JSON_VALUE(c."DOC", '$.u' RETURNING UUID) = ? AND c."id" = 'a'""", true)]
        [InlineData("""? = JSON_VALUE(c."DOC", '$.u' RETURNING UUID) OR c."id" = 'a'""", false)]
        [InlineData("""JSON_VALUE(c."DOC", '$.u' RETURNING UUID) IN (?, ?) AND c."id" = 'a'""", true)]
        [InlineData("""JSON_VALUE(c."DOC", '$.b' RETURNING VARBINARY(4)) = ? AND c."id" = 'a'""", true)]
        [InlineData("""JSON_VALUE(c."DOC", '$.b' RETURNING VARBINARY) = ? AND c."id" = 'a'""", true)]
        [InlineData("""JSON_VALUE(c."DOC", '$.b' RETURNING BINARY(3)) IN (?, ?) AND c."id" = 'a'""", true)]
        public void AUuidOrBinaryParameterIsNeverSent(string predicate, bool besideSent)
        {
            var query = Query($"""SELECT c."id" FROM items AS c WHERE {predicate}""");

            query.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Should().BeEmpty("no slot holds the value: " + query.Sql);
            if (besideSent)
                query.Sql.Should().Contain("c.id = @p", "the conjunct beside it is sent");
        }

        /// <summary>
        /// A parameter of a collection type is never sent, as no literal of one is: Calcite holds its value as a Java list
        /// or map, whose numbers the SDK writes as objects, and nobody has shown the service's comparison of one to be
        /// Calcite's. A comparison with one is computed in process, and a conjunct beside it is still sent.
        /// </summary>
        /// <remarks>
        /// <c>JSON_QUERY(… RETURNING INTEGER ARRAY) &lt;&gt; ?</c> was sent as <c>c.a != @p0</c>, bound to the
        /// <c>java.util.List</c> of <c>java.lang.Integer</c> Calcite holds the array in, which the SDK writes as an array
        /// of objects no stored array equals, so the statement kept the document Calcite drops
        /// (<see cref="CosmosConnectionPlanningTests"/>).
        /// </remarks>
        [Theory]
        [InlineData("""JSON_QUERY(c."DOC", '$.a' RETURNING INTEGER ARRAY) <> ? AND c."id" = 'a'""", true)]
        [InlineData("""JSON_QUERY(c."DOC", '$.a' RETURNING INTEGER MULTISET) <> ? AND c."id" = 'a'""", true)]
        [InlineData("""JSON_QUERY(c."DOC", '$.a' RETURNING DOUBLE ARRAY) <> ? AND c."id" = 'a'""", true)]
        [InlineData("""? <> JSON_QUERY(c."DOC", '$.v' RETURNING VARCHAR ARRAY) OR c."id" = 'a'""", false)]
        [InlineData("""JSON_QUERY(c."DOC", '$.m' RETURNING MAP<VARCHAR, INTEGER>) <> ? AND c."id" = 'a'""", true)]
        public void ACollectionParameterIsNeverSent(string predicate, bool besideSent)
        {
            var query = Query($"""SELECT c."id" FROM items AS c WHERE {predicate}""");

            query.Parameters.Select(p => p.Value).OfType<CosmosDynamicValue>().Should().BeEmpty("no slot holds the collection: " + query.Sql);
            if (besideSent)
                query.Sql.Should().Contain("c.id = @p", "the conjunct beside it is sent");
        }

        /// <remarks>
        /// Which is the whole of the fix. Nothing here has a value to record, and the ordinal is what
        /// the plan does know — a consumer that casts its parameters, as a provider generating SQL
        /// should, gives it the type as well.
        /// </remarks>
        [Fact]
        public void TheValueIsNeverRead()
        {
            var query = Query("""SELECT c."id" FROM items AS c WHERE c."id" = ?""");

            query.Parameters.Should().NotBeEmpty()
                .And.OnlyContain(p => p.Value is CosmosDynamicValue && ((CosmosDynamicValue)p.Value).Ordinal == 0, "only the ordinal, and no value was invented");
        }

        /// <summary>
        /// A parameter bound to SQL's NULL keeps no row: where the operator would keep one for the JSON null it arrives
        /// as, the statement tests it beside the comparison — before it in a positive position, after it under a
        /// <c>NOT</c> — and where the operator answers so already, it does not. Since 3B's switch the test is the rendering
        /// graph's choice among the forms its templates propose, the cheapest that keeps Calcite's rows: over <c>id</c> and
        /// <c>_ts</c>, which are never null, <c>=</c> and <c>&lt;=</c> need none, the service comparing a value with a JSON
        /// null as undefined, while <c>!=</c> is true against one, so <c>&lt;&gt;</c> and <c>NOT =</c> keep it, and no
        /// test of the path's own is written beside it (<c>RenderingParameterTests</c> holds the twelve guards over a path
        /// that may be null).
        /// </summary>
        /// <remarks>
        /// Measured on the emulator over a path declared a string or null (the differential's parameter rows): bound
        /// to a null, <c>c.t = @p</c>, <c>&lt;= @p</c>, <c>&gt;= @p</c> and <c>BETWEEN</c> kept the document storing a
        /// null, and <c>!= @p</c> and <c>NOT (c.t = @p)</c> every document holding anything else, where Calcite keeps
        /// none. The service's <c>&lt;</c> and <c>&gt;</c> against a JSON null are false, and its <c>&lt;=</c> and
        /// <c>&gt;=</c> true, so the first pair needs no test where it is positive and the second where it is not.
        /// </remarks>
        [Theory]
        [InlineData("""c."id" = ?""", @"WHERE \(c\.id = @p0\)$")]
        [InlineData("""c."id" <> ?""", @"WHERE \(NOT IS_NULL\(@p1\) AND \(c\.id != @p0\)\)$")]
        [InlineData("""NOT (c."id" = ?)""", @"WHERE \(NOT \(\(c\.id = @p0\) OR IS_NULL\(@p1\)\)\)$")]
        [InlineData("""c."_ts" <= ?""", @"WHERE \(c\._ts <= @p0\)$")]
        [InlineData("""c."_ts" >= ?""", @"WHERE \(c\._ts >= @p0\)$")]
        [InlineData("""c."_ts" < ?""", @"WHERE \(c\._ts < @p0\)$")]
        public void ANullParameterIsTestedWhereTheOperatorWouldKeepARowForIt(string predicate, string written)
        {
            var query = Query($"""SELECT c."id" FROM items AS c WHERE {predicate}""");

            query.Sql.Should().MatchRegex(written);
            query.Parameters.Should().OnlyContain(p => p.Value is CosmosDynamicValue && ((CosmosDynamicValue)p.Value).Ordinal == 0,
                "the test reads the same parameter: " + query.Sql);
        }

        /// <summary>
        /// The slot is closed at execution, out of the context the run supplies.
        /// </summary>
        [Fact]
        public void BindingFillsTheSlotFromTheDataContext()
        {
            var query = Query("""SELECT c."id" FROM items AS c FETCH NEXT ? ROWS ONLY""");

            var bound = CosmosQueries.Bind(query, new Context(new Dictionary<string, object?> { ["?0"] = java.lang.Integer.valueOf(20) }));

            bound.Sql.Should().Be(query.Sql, "the statement is the same statement every execution");
            bound.Parameters[0].Value.Should().Be(20L, "and the value arrives as a literal of that type would have");
        }

        /// <summary>
        /// A statement carrying no parameter of its own is handed back untouched.
        /// </summary>
        [Fact]
        public void BindingLeavesAnOrdinaryStatementAlone()
        {
            var query = Query("""SELECT c."id" FROM items AS c FETCH NEXT 3 ROWS ONLY""");

            CosmosQueries.Bind(query, new Context(new Dictionary<string, object?>())).Should().Be(query);
        }

        /// <summary>
        /// A parameter bound to a value that is an infinity once converted fails the statement by name wherever the
        /// statement reads it: added into a projected column, or as a column's value under a <c>COALESCE</c> or a
        /// <c>CASE</c>; a finite value is sent. Compared, it is no longer read by the statement since 3B's switch
        /// (<see cref="AnInfinityComparedWithAnUndeclaredNumberIsComparedByCalcite"/>).
        /// </summary>
        /// <remarks>
        /// Through Calcite's own driver the string <c>'1e400'</c> bound to a <c>DOUBLE</c> parameter is +Infinity, which
        /// Calcite compares and projects. The SDK writes it as the JSON string <c>"Infinity"</c>: a projected sum over it
        /// came back null where Calcite answers the infinity, and a column holding it failed when the row was read, its
        /// reader refusing a string.
        /// </remarks>
        [Theory]
        [InlineData("""SELECT c."id", JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) + ? FROM items AS c""")]
        [InlineData("""SELECT c."id", COALESCE(JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE), ?) FROM items AS c""")]
        [InlineData("""SELECT c."id", CASE WHEN JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) > 0 THEN ? ELSE 0E0 END FROM items AS c""")]
        public void AValueThatIsAnInfinityOnceConvertedFailsByNameWhereverItIsRead(string sql)
        {
            var query = Query(sql);
            query.Parameters.Should().Contain(p => p.Value is CosmosDynamicValue, "the statement reads the parameter: " + query.Sql);

            FluentActions.Invoking(() => CosmosQueries.Bind(query, new Context(new Dictionary<string, object?> { ["?0"] = "1e400" }))).Should().Throw<CosmosExecutionException>()
                .WithMessage("Parameter ?0 holds Infinity, which the Cosmos DB SDK writes as a JSON string rather than a number*");
            CosmosQueries.Bind(query, new Context(new Dictionary<string, object?> { ["?0"] = "2.5" })).Parameters.Select(p => p.Value).Should().Contain(2.5d,
                "a finite value is sent as the double Calcite converts it to");
        }

        /// <summary>
        /// A <c>DOUBLE</c> reading of an undeclared path compared with a parameter is computed in process since 3B's switch:
        /// the path may hold an integer past 2^53, which Calcite reads as its double and the service compares as held, so no
        /// form is proven (a correctness fix). The statement reads no slot of the parameter, so a value that is an infinity
        /// once converted reaches Calcite's comparison alone, which compares it, as Calcite answers.
        /// </summary>
        [Fact]
        public void AnInfinityComparedWithAnUndeclaredNumberIsComparedByCalcite()
        {
            const string Sql = """SELECT c."id" FROM items AS c WHERE JSON_VALUE(c."DOC", '$.n' RETURNING DOUBLE) < ?""";
            PlanText(Sql).Should().Contain("ClrCursorFilter", "the comparison is Calcite's: " + PlanText(Sql));

            var query = Query(Sql);
            query.Parameters.Should().NotContain(p => p.Value is CosmosDynamicValue, "the statement reads no slot of the parameter: " + query.Sql);
            CosmosQueries.Bind(query, new Context(new Dictionary<string, object?> { ["?0"] = "1e400" })).Should().Be(query, "nothing is bound, so nothing is refused");
        }

        /// <summary>Answers every statement with the rows it was given, and records each statement.</summary>
        sealed class Answering(params string[] rows) : ICosmosQueryExecutor
        {

            public List<CosmosQuery> Executed { get; } = new();

            public async System.Threading.Tasks.ValueTask<Apache.Calcite.Extensions.Runtime.IClrCursor<System.Text.Json.JsonElement>> OpenAsync(CosmosQuery query,
                Microsoft.Azure.Cosmos.PartitionKey? partitionKey = null, System.Threading.CancellationToken cancellationToken = default)
            {
                Executed.Add(query);
                await System.Threading.Tasks.Task.Yield();
                return Infrastructure.ListCursor.Documents(rows);
            }

        }

        /// <summary>
        /// <c>COUNT(*)</c> over a declared string's equality with a parameter, which the aggregate rule converts into the
        /// statement (the soundness review's second shape): implemented without a throw and answering for a value that can
        /// be sent, and failing by name for a lone surrogate, which no target can be sent. A recheck needs the statement's
        /// rows, which a grouping does not leave, so the statement carries nothing a value that cannot be sent sends instead,
        /// and the bind refuses one by name, as before (spec §3.6).
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task ACountOverATextParameterIsImplementedAndALoneSurrogateFailsByName()
        {
            var declared = TestReasoning.Bind(new CosmosContainerMetadata("items", new[] { "/k" }))
                .WithFacts(CosmosSchemaRecognition.ReadFrom(System.Text.Json.Nodes.JsonNode.Parse("""{ "type": "object", "properties": { "t": { "type": "string" } } }""")));
            var best = PlanToCosmos("""SELECT COUNT(*) AS n FROM items AS c WHERE JSON_VALUE(c."DOC", '$.t') = ?""", null, declared);
            RelOptUtil.toString(best).Should().Contain("CosmosAggregate", "the count is the statement's");

            var query = CosmosConverters.GenerateQuery(FindCosmos(best), best.getCluster().getRexBuilder()).Query;
            (query.Order, query.Fallbacks, query.Fallback).Should().Be((null, null, null));

            var executor = new Answering("""{ "n": 2 }""");
            var rows = await Infrastructure.ListCursor.CollectAsync(await CosmosCursors.OpenAsync(executor, new Context(new Dictionary<string, object?> { ["?0"] = "bikes" }), query,
                row => row.EnumerateObject().Single().Value.GetInt64(), System.Threading.CancellationToken.None));
            rows.Should().Equal(2L);
            executor.Executed.Single().Parameters.Select(p => p.Value).Should().Contain("bikes");

            await FluentActions.Awaiting(async () => await CosmosCursors.OpenAsync(executor, new Context(new Dictionary<string, object?> { ["?0"] = "a\uD83D" }), query,
                row => row.EnumerateObject().Single().Value.GetInt64(), System.Threading.CancellationToken.None)).Should().ThrowAsync<CosmosExecutionException>()
                .WithMessage("Parameter ?0 holds a lone surrogate*");
            executor.Executed.Should().ContainSingle("nothing more is sent");
        }

        /// <summary>
        /// A data context holding nothing but the values a run supplies.
        /// </summary>
        sealed class Context : org.apache.calcite.DataContext
        {

            readonly Dictionary<string, object?> _values;

            /// <summary>
            /// Initializes a new instance.
            /// </summary>
            /// <param name="values">The values, keyed as Calcite keys them.</param>
            public Context(Dictionary<string, object?> values)
            {
                _values = values;
            }

            /// <inheritdoc />
            public org.apache.calcite.schema.SchemaPlus getRootSchema() => null!;

            /// <inheritdoc />
            public org.apache.calcite.adapter.java.JavaTypeFactory getTypeFactory() => null!;

            /// <inheritdoc />
            public org.apache.calcite.linq4j.QueryProvider getQueryProvider() => null!;

            /// <inheritdoc />
            public object get(string name) => _values.TryGetValue(name, out var value) ? value! : null!;

        }

    }

}
